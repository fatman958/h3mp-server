using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using H3MP.DedicatedServer;
using H3MP.DedicatedServer.Net;
using H3MP.DedicatedServer.Protocol;
using H3MP.LaserSync;
using H3MP.SelfTest;

// End-to-end self test: starts the real server on loopback and drives it with hand-written clients
// that speak the wire protocol exactly as the mod's Client does.

int checks = 0, failures = 0;
void Check(bool ok, string what)
{
    checks++;
    if (!ok) failures++;
    Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + what);
}
void Section(string s) => Console.WriteLine($"\n== {s}");

var logLines = new List<string>();
var log = new Logger { Min = LogLevel.Debug };
log.Sink = l => { lock (logLines) logLines.Add(l); };

static Task<T> OnLoop<T>(GameServer s, Func<T> f)
{
    var tcs = new TaskCompletionSource<T>();
    s.Post(() => { try { tcs.SetResult(f()); } catch (Exception e) { tcs.SetException(e); } });
    return tcs.Task;
}

static async Task<(TestClient c, List<(ServerPackets id, R r)> got)> Join(
    int port, string name, string scene, int instance = 0, int iff = 0, int color = 0,
    Action<R>? onWelcome = null, string? joinPassword = null, bool bindUdp = true)
{
    var c = await TestClient.ConnectAsync(
        port, useTls: joinPassword != null, trustTestCertificate: joinPassword != null);
    var w = await c.ExpectTcp(ServerPackets.welcome);
    var copy = new R(w.Bytes);
    w.S(); c.Id = w.I();
    onWelcome?.Invoke(copy);
    string challenge = ReadJoinChallenge(w.Bytes);
    var welcome = new W(ClientPackets.welcomeReceived).I(c.Id).S(name).S(scene).I(instance).I(iff).I(color);
    if (joinPassword != null)
    {
        if (string.IsNullOrEmpty(challenge))
            welcome.S(joinPassword);
        else
        {
            byte[] proof = System.Security.Cryptography.HMACSHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(joinPassword),
                System.Text.Encoding.UTF8.GetBytes(challenge));
            welcome.S(Convert.ToBase64String(proof)).S(UdpSessionCrypto.SecureCapability);
            c.EnableSecureTransport(joinPassword, challenge);
        }
    }
    await c.SendTcpPlain(welcome.Framed());
    if (bindUdp) c.UdpHello();
    var got = new List<(ServerPackets, R)>();
    while (true)
    {
        var x = await TestClient.Next(c.Tcp, 2000) ?? throw new TestFailure($"{name}: join timed out");
        var id = (ServerPackets)x.id;
        got.Add((id, new R(x.body)));
        if (id == ServerPackets.connectionComplete) break;
    }
    return (c, got);
}

static string ReadJoinChallenge(byte[] body)
{
    var welcome = new R(body);
    _ = welcome.S();
    _ = welcome.I();
    _ = welcome.By();
    _ = welcome.B();
    _ = welcome.I();
    _ = welcome.I();
    _ = welcome.B();
    int healthCount = welcome.I();
    for (int i = 0; i < healthCount; i++)
    {
        _ = welcome.S();
        int instanceCount = welcome.I();
        for (int j = 0; j < instanceCount; j++)
        {
            _ = welcome.I();
            _ = welcome.F();
            _ = welcome.I();
        }
    }
    int customCount = welcome.I();
    for (int i = 0; i < customCount; i++)
    {
        _ = welcome.S();
        _ = welcome.I();
    }
    int spectatorCount = welcome.I();
    for (int i = 0; i < spectatorCount; i++) _ = welcome.I();
    return welcome.Remaining > 0 ? welcome.S() : "";
}

static W State(float health) => new W(ClientPackets.playerState)
    .V(1, 2, 3).Q(0, 0, 0, 1).V(4, 5, 6).Q(0, 0, 0, 1).V(7, 8, 9).Q(0, 0, 0, 1)
    .V(10, 11, 12).Q(0, 0, 0, 1).V(13, 14, 15).Q(0, 0, 0, 1).F(health).I(100).Sh(0);

static float ReadHealth(R r) { r.I(); for (int i = 0; i < 35; i++) r.F(); return r.F(); }

static async Task<(int id, R body)> ReadRawTcpPacket(NetworkStream stream)
{
    byte[] header = new byte[4];
    await stream.ReadExactlyAsync(header).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
    int length = BitConverter.ToInt32(header);
    if (length < 4 || length > 1024 * 1024) throw new TestFailure($"invalid test index-server frame length {length}");
    byte[] payload = new byte[length];
    await stream.ReadExactlyAsync(payload).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
    return (BitConverter.ToInt32(payload), new R(payload[4..]));
}

string? tlsDirectory = null;
try
{
    tlsDirectory = Path.Combine(Path.GetTempPath(), $"h3mp-test-tls-{Guid.NewGuid():N}");
    Directory.CreateDirectory(tlsDirectory);
    string tlsCertificatePath = Path.Combine(tlsDirectory, "server.pfx");
    const string tlsCertificatePassword = "test-certificate-password";
    using (RSA rsa = RSA.Create(2048))
    {
        var request = new CertificateRequest(
            "CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        File.WriteAllBytes(tlsCertificatePath,
            certificate.Export(X509ContentType.Pfx, tlsCertificatePassword));
    }

    Section("Secure UDP record codec");
    {
        const string password = "test-password-with-at-least-16-bytes";
        const string challenge = "per-client-random-challenge";
        var clientCrypto = UdpSessionCrypto.Derive(password, challenge);
        var serverCrypto = UdpSessionCrypto.Derive(password, challenge);
        byte[] payload = State(55f).Framed();
        byte[] datagram = clientCrypto.EncryptClientDatagram(27, payload);
        Check(BitConverter.ToInt32(datagram) == 27 &&
              datagram.Length <= sizeof(int) + payload.Length + UdpSessionCrypto.MaxOverhead &&
              serverCrypto.TryDecryptClientDatagram(27, datagram[sizeof(int)..], out byte[] decoded) ==
                  UdpDecryptStatus.Success && decoded.SequenceEqual(payload),
              "client/server derive compatible directional keys and preserve the UDP payload");
        Check(serverCrypto.TryDecryptClientDatagram(27, datagram[sizeof(int)..], out _) ==
                  UdpDecryptStatus.Replay,
              "replaying an authenticated datagram is rejected");
        byte[] tampered = clientCrypto.EncryptClientDatagram(27, payload);
        tampered[^1] ^= 0x80;
        Check(serverCrypto.TryDecryptClientDatagram(27, tampered[sizeof(int)..], out _) ==
                  UdpDecryptStatus.AuthenticationFailed,
              "tampered ciphertext or authentication tags are rejected");
        byte[] reply = serverCrypto.EncryptServerDatagram(27, payload);
        Check(clientCrypto.TryDecryptServerDatagram(27, reply, out byte[] replyPayload) ==
                  UdpDecryptStatus.Success && replyPayload.SequenceEqual(payload),
              "server-to-client keys are independently authenticated");
        bool weakPasswordRejected = false;
        try { UdpSessionCrypto.Derive("short", challenge); }
        catch (ArgumentException) { weakPasswordRejected = true; }
        Check(weakPasswordRejected, "secure UDP refuses low-entropy short passwords");

        var clientTcp = UdpSessionCrypto.Derive(password, challenge, "TCP");
        var serverTcp = UdpSessionCrypto.Derive(password, challenge, "TCP");
        byte[] tcpRecord = clientTcp.EncryptClientRecord(27, payload);
        Check(serverTcp.TryDecryptClientRecord(27, tcpRecord, out byte[] tcpPayload) ==
                  UdpDecryptStatus.Success && tcpPayload.SequenceEqual(payload),
              "TCP records use separate directional keys and preserve packet contents");
        Check(serverTcp.TryDecryptClientRecord(27, tcpRecord, out _) == UdpDecryptStatus.Replay,
              "replaying an authenticated TCP record is rejected");
        var wrongTransport = UdpSessionCrypto.Derive(password, challenge, "UDP");
        Check(wrongTransport.TryDecryptClientRecord(27, tcpRecord, out _) ==
                  UdpDecryptStatus.AuthenticationFailed,
              "TCP records cannot be authenticated with UDP transport keys");
    }

    Section("Laser attachment state");
    {
        var state = Enumerable.Repeat((byte)0x7f, LaserState.Offset + LaserState.Size).ToArray();
        Check(LaserState.Write(state, 2, 3, 400) &&
              state.Take(LaserState.Offset).All(b => b == 0x7f) &&
              LaserState.TryRead(state, out int setting, out int color, out int zero) &&
              setting == 2 && color == 3 && zero == 400,
              "laser state round-trips without changing H3MP attachment fields");
        Check(!LaserState.Write(state, 2, 3, 400) && LaserState.Write(state, 0, 3, 400),
              "laser updates are marked changed only when their state changes");
        Check(!LaserState.TryRead(new byte[LaserState.Offset], out _, out _, out _),
              "stock H3MP attachment data has no laser extension");
        state[LaserState.Offset + 3] = 2;
        Check(!LaserState.TryRead(state, out _, out _, out _),
              "unknown laser state versions are ignored");
        Check(LaserState.ValidIndex(0, 0) && LaserState.ValidIndex(2, 3) &&
              !LaserState.ValidIndex(-1, 3) && !LaserState.ValidIndex(3, 3) &&
              !LaserState.ValidIndex(1, 0),
              "laser indices reject negative and out-of-range values");
    }

    // ------------------------------------------------------------------------------------------
    Section("Packet encoding (server Packet vs. independent raw encoding)");
    {
        Check(Packet.Create(5).Write(1).ToFramed().SequenceEqual(new byte[] { 8, 0, 0, 0, 5, 0, 0, 0, 1, 0, 0, 0 }),
              "frame = [int len][int id][fields], little-endian");

        var w = new W(ClientPackets.welcomeReceived).I(-7).S("h\u00e9llo").B(true).L(1L << 40).F(1.5f).V(1, 2, 3).Q(0, 0, 0, 1);
        var p = Packet.Parse(w.Payload());
        Check(p.ReadInt() == (int)ClientPackets.welcomeReceived, "id round-trips");
        Check(p.ReadInt() == -7, "int");
        Check(p.ReadString() == "h?llo", "string: length-prefixed ASCII, non-ASCII -> '?' (same as upstream)");
        Check(p.ReadBool() && p.ReadLong() == 1L << 40 && p.ReadFloat() == 1.5f, "bool/long/float");
        Check(p.ReadVector3() == new Vec3(1, 2, 3) && p.ReadQuaternion() == Quat.Identity, "Vector3/Quaternion");
        Check(p.UnreadLength == 0, "no trailing bytes");

        var r = new R(Packet.Create(ServerPackets.spawnPlayer).Write(3).Write("abc").Write(true).ToArray()[4..]);
        Check(r.I() == 3 && r.S() == "abc" && r.B() && r.Remaining == 0, "server-written packet decodes with independent reader");

        bool threw = false;
        try { var q = Packet.Parse(new byte[] { 1, 0, 0, 0 }); q.ReadInt(); q.ReadInt(); } catch (ProtocolException) { threw = true; }
        Check(threw, "underflow raises ProtocolException (not IndexOutOfRange)");
        threw = false;
        try { Packet.Parse(new byte[] { 0xFF, 0xFF, 0xFF, 0x7F }).ReadString(); } catch (ProtocolException) { threw = true; }
        Check(threw, "oversized string length raises ProtocolException");

        var objectCache = new ObjectRegistry();
        objectCache.Update(5, 1, "S", 0, (int)ServerPackets.trackedObject, new byte[8]);
        Check(objectCache.CachedBytes == 8 &&
              objectCache.CanStore(5, 16, maxObjects: 1, maxBytes: 16) &&
              !objectCache.CanStore(5, 17, maxObjects: 1, maxBytes: 16),
              "tracked-object cache accounts replacement payloads against its byte limit");
        objectCache.Remove(5);
        Check(objectCache.CachedBytes == 0, "removing an object releases its cached-byte budget");

        var normalized = new ServerConfig { ServerName = null!, MinimumLogLevel = null!, NameplateMode = 7, RadarMode = -1 };
        normalized.Normalize();
        Check(normalized.ServerName == "Default Server Name" && normalized.MinimumLogLevel == "Trace" &&
              normalized.NameplateMode == 2 && normalized.RadarMode == 0,
              "nullable and out-of-range configuration values normalize safely");
        var modlistConfig = new ServerConfig
        {
            ModlistEnforcement = 1,
            RequiredMods = new List<string> { "com.example.required", "com.example.required" }
        };
        modlistConfig.Normalize();
        Check(modlistConfig.ModlistEnforcement == 1 &&
              modlistConfig.RequiredMods.SequenceEqual(new[] { "com.example.required" }),
              "mod-list config preserves the policy and removes duplicate plugin IDs");
        var exactModlistConfig = new ServerConfig { ModlistEnforcement = 0 };
        exactModlistConfig.Normalize();
        Check(exactModlistConfig.ModlistEnforcement == 0,
              "exact-match mod-list enforcement remains configurable");
        bool invalidPluginIdRejected = false;
        try
        {
            new ServerConfig { RequiredMods = new List<string> { "non-ascii-\u00e9" } }.Normalize();
        }
        catch (InvalidOperationException)
        {
            invalidPluginIdRejected = true;
        }
        Check(invalidPluginIdRejected, "mod-list config rejects IDs that the ASCII wire format cannot preserve");
        var hardened = new ServerConfig();
        Check(hardened.IndexServerTlsEnabled && !hardened.IndexServerAllowPlaintext,
              "index-server defaults require TLS and reject plaintext legacy connections");
        Check(new ServerConfig().MinimumLogLevel == "Trace" &&
              new Logger().Min == LogLevel.Trace &&
              !new ServerConfig().LogPacketPayloads,
              "all diagnostic levels and packet metadata are enabled by default without packet-body hex");
        var filteredLines = new List<string>();
        var filteredLog = new Logger { Min = LogLevel.Warn, Sink = filteredLines.Add };
        filteredLog.Trace("trace"); filteredLog.Debug("debug"); filteredLog.Info("info");
        filteredLog.Warn("warn"); filteredLog.Error("error");
        Check(filteredLines.Count == 2 && filteredLines[0].Contains("warn") && filteredLines[1].Contains("error"),
              "configured minimum log level continues to filter lower-severity entries");
        Check(new ServerConfig().TickRate == 60, "default server tick rate is 60 Hz for smoother pose relays");
        Check(new ServerConfig().UdpEncryptionRequired,
              "authenticated UDP is required by default");
        Check(new ServerConfig().TcpEncryptionRequired,
              "authenticated TCP is required by default");
        bool secureConfigRequiresSecret = false;
        try
        {
            new GameServer(new ServerConfig { Port = 0, BanFile = null },
                new Logger { Min = LogLevel.Error }).Start();
        }
        catch (InvalidOperationException)
        {
            secureConfigRequiresSecret = true;
        }
        Check(secureConfigRequiresSecret,
              "secure transport startup refuses a missing or too-short shared secret");
        string previousDirectory = Environment.CurrentDirectory;
        string generatedCertificatePath = Path.Combine(tlsDirectory!, "game-server.pfx");
        GameServer? runningTlsTestServer = null;
        try
        {
            Environment.CurrentDirectory = tlsDirectory!;
            var generatedCertificateConfig = new ServerConfig
            {
                Port = 0,
                JoinPassword = "password-test-secret-at-least-16-bytes",
                GameTlsCertificatePath = null,
                GameTlsCertificatePassword = null,
                BanFile = null,
                LogFile = null,
                FeatureDataFile = null
            };
            var generatedCertificateServer = new GameServer(
                generatedCertificateConfig, new Logger { Min = LogLevel.Error });
            generatedCertificateServer.Start();
            runningTlsTestServer = generatedCertificateServer;
            string generatedFingerprint;
            using (var generatedCertificate = new X509Certificate2(
                       generatedCertificatePath, string.Empty, X509KeyStorageFlags.EphemeralKeySet))
            {
                generatedFingerprint = Convert.ToHexString(
                    SHA256.HashData(generatedCertificate.RawData));
                Check(generatedCertificate.HasPrivateKey &&
                      DateTime.UtcNow >= generatedCertificate.NotBefore.ToUniversalTime() &&
                      DateTime.UtcNow <= generatedCertificate.NotAfter.ToUniversalTime(),
                      "secure startup generates a valid persistent certificate when none is configured");
            }
            Check(File.Exists(generatedCertificatePath),
                  "generated game TLS certificate is written to the default path");
            if (!OperatingSystem.IsWindows())
            {
                UnixFileMode sharedPermissions = UnixFileMode.GroupRead | UnixFileMode.GroupWrite |
                    UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite |
                    UnixFileMode.OtherExecute;
                Check((File.GetUnixFileMode(generatedCertificatePath) & sharedPermissions) == 0,
                      "generated certificate file is restricted to its owner");
            }
            var (generatedCertificateClient, _) = await Join(
                generatedCertificateServer.Port, "generated-tls", "Sandbox",
                joinPassword: "password-test-secret-at-least-16-bytes");
            Check(generatedCertificateClient.Id == 1,
                  "secure client completes TLS and joins with the generated certificate");
            generatedCertificateClient.Dispose();
            await generatedCertificateServer.StopAsync();
            runningTlsTestServer = null;

            var restartedCertificateServer = new GameServer(
                new ServerConfig
                {
                    Port = 0,
                    JoinPassword = "password-test-secret-at-least-16-bytes",
                    GameTlsCertificatePath = null,
                    GameTlsCertificatePassword = null,
                    BanFile = null,
                    LogFile = null,
                    FeatureDataFile = null
                }, new Logger { Min = LogLevel.Error });
            restartedCertificateServer.Start();
            runningTlsTestServer = restartedCertificateServer;
            using var reusedCertificate = new X509Certificate2(
                generatedCertificatePath, string.Empty, X509KeyStorageFlags.EphemeralKeySet);
            Check(Convert.ToHexString(SHA256.HashData(reusedCertificate.RawData)) == generatedFingerprint,
                  "generated certificate identity is reused across server restarts");
            await restartedCertificateServer.StopAsync();
            runningTlsTestServer = null;

            string invalidCertificatePath = Path.Combine(tlsDirectory!, "invalid-server.pfx");
            byte[] invalidCertificateContents = [1, 2, 3, 4];
            await File.WriteAllBytesAsync(invalidCertificatePath, invalidCertificateContents);
            bool invalidCertificateRejected = false;
            try
            {
                new GameServer(
                    new ServerConfig
                    {
                        Port = 0,
                        JoinPassword = "password-test-secret-at-least-16-bytes",
                        GameTlsCertificatePath = invalidCertificatePath,
                        BanFile = null
                    }, new Logger { Min = LogLevel.Error }).Start();
            }
            catch (InvalidOperationException)
            {
                invalidCertificateRejected = true;
            }
            Check(invalidCertificateRejected &&
                  (await File.ReadAllBytesAsync(invalidCertificatePath)).SequenceEqual(invalidCertificateContents),
                  "an invalid existing certificate is rejected without being overwritten");
        }
        finally
        {
            try
            {
                if (runningTlsTestServer != null) await runningTlsTestServer.StopAsync();
            }
            finally
            {
                Environment.CurrentDirectory = previousDirectory;
            }
        }
        bool plaintextPasswordConfigRejected = false;
        try
        {
            new GameServer(new ServerConfig
                {
                    Port = 0,
                    JoinPassword = "legacy-password",
                    JoinChallengeEnabled = false,
                    UdpEncryptionRequired = false,
                    TcpEncryptionRequired = false,
                    BanFile = null
                }, new Logger { Min = LogLevel.Error }).Start();
        }
        catch (InvalidOperationException)
        {
            plaintextPasswordConfigRejected = true;
        }
        Check(plaintextPasswordConfigRejected,
              "password-protected legacy configuration refuses to disable the challenge");

        string directoryAsBanFile = Path.Combine(Path.GetTempPath(), $"h3mp-ban-dir-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directoryAsBanFile);
        try
        {
            var unreadableBanList = new BanList(directoryAsBanFile);
            Check(unreadableBanList.LoadError != null, "ban-file read failures are reported instead of silently ignored");
        }
        finally
        {
            Directory.Delete(directoryAsBanFile);
        }

        bool missingConfigReported = false;
        try { ServerConfig.Load(Path.Combine(Path.GetTempPath(), $"h3mp-missing-{Guid.NewGuid():N}.json")); }
        catch (FileNotFoundException) { missingConfigReported = true; }
        Check(missingConfigReported, "an explicitly configured but missing config file is reported");
    }

    // ------------------------------------------------------------------------------------------
    Check(!new ServerConfig().PassthroughRelay, "opaque packet relay is disabled by default");
    Check(!new ServerConfig().IndexServerEnabled, "public index-server listing is disabled by default");
    Check(new ServerConfig().ModlistEnforcement == 2 && new ServerConfig().RequiredMods.Count == 0,
          "index-server mod-list enforcement defaults to disabled");

    Section("H3MP index-server listing and password");
    {
        var indexListener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        indexListener.Start();
        int indexPort = ((System.Net.IPEndPoint)indexListener.LocalEndpoint).Port;
        var indexCfg = new ServerConfig
        {
            Port = 0,
            UdpEncryptionRequired = false,
            TcpEncryptionRequired = false,
            MaxClientCount = 1,
            MaxConnectionsPerIp = 0,
            MaxConnectsPerIpPerMinute = 0,
            BanFile = null,
            ServerName = "Index Test",
            IndexServerEnabled = true,
            IndexServerAddress = "127.0.0.1",
            IndexServerPort = indexPort,
            IndexServerPassword = "vr-server-key",
            ModlistEnforcement = 1,
            RequiredMods = new List<string> { "com.example.core", "com.example.gameplay" },
            IndexServerTlsEnabled = false,
            IndexServerAllowPlaintext = true
        };
        var indexGame = new GameServer(indexCfg, new Logger { Min = LogLevel.Error });
        indexGame.Start();
        using var indexTcp = await indexListener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(3));
        indexListener.Stop();
        NetworkStream indexStream = indexTcp.GetStream();
        await indexStream.WriteAsync(new W(0).S("Index test server").I(1).S("1.9.9").Framed());

        var welcome = await ReadRawTcpPacket(indexStream);
        var list = await ReadRawTcpPacket(indexStream);
        string version = welcome.body.S();
        string serverName = list.body.S();
        int playerLimit = list.body.I();
        bool hasPassword = list.body.B();
        string passwordHash = list.body.S();
        int advertisedPort = list.body.USh();
        byte modlistEnforcement = list.body.By();
        int modCount = modlistEnforcement == 2 ? 0 : list.body.I();
        var advertisedMods = new List<string>();
        for (int i = 0; i < modCount; ++i)
            advertisedMods.Add(list.body.S());
        Check(welcome.id == 0 && version == "1.14.1" &&
              list.id == 3 && serverName == "Index Test" && playerLimit == 1 &&
              hasPassword && passwordHash == Convert.ToHexString(
                  System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes("vr-server-key"))) &&
              advertisedPort == indexGame.Port && modlistEnforcement == 1 && modCount == 2 &&
              advertisedMods.SequenceEqual(new[] { "com.example.core", "com.example.gameplay" }) &&
              list.body.Remaining == 0,
              "server advertises required mods and the configured enforcement mode to the H3MP index");

        await indexStream.WriteAsync(new W(3).I(321).Framed());
        var firstCount = await ReadRawTcpPacket(indexStream);
        Check(firstCount.id == 7 && firstCount.body.I() == 0,
              "listed server publishes its current player count");

        await indexStream.WriteAsync(new W(1).L(123456).Framed());
        var ping = await ReadRawTcpPacket(indexStream);
        Check(ping.id == 1 && ping.body.L() == 123456,
              "index-server ping requests are echoed");

        await indexStream.WriteAsync(new W(5).I(9001).Framed());
        var firstApproval = await ReadRawTcpPacket(indexStream);
        Check(firstApproval.id == 8 && firstApproval.body.B() &&
              firstApproval.body.I() == 9001 && firstApproval.body.Remaining == 0,
              "index-server join requests are approved when a slot is free");

        var (indexPlayer, _) = await Join(indexGame.Port, "index-player", "IndexRoom");
        var occupiedCount = await ReadRawTcpPacket(indexStream);
        Check(occupiedCount.id == 7 && occupiedCount.body.I() == 1,
              "player joins update the public server count");
        await indexStream.WriteAsync(new W(5).I(9002).Framed());
        var fullApproval = await ReadRawTcpPacket(indexStream);
        Check(fullApproval.id == 8 && !fullApproval.body.B() &&
              fullApproval.body.I() == 9002 && fullApproval.body.Remaining == 0,
              "index-server join requests are refused when the server is full");

        indexPlayer.Dispose();
        var vacantCount = await ReadRawTcpPacket(indexStream);
        Check(vacantCount.id == 7 && vacantCount.body.I() == 0,
              "disconnects update the public server count");
        var indexStop = indexGame.StopAsync();
        var unlist = await ReadRawTcpPacket(indexStream);
        Check(unlist.id == 4 && unlist.body.Remaining == 0,
              "graceful shutdown removes the server from the public listing");
        await indexStop;

        var noModlistListener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        noModlistListener.Start();
        int noModlistPort = ((System.Net.IPEndPoint)noModlistListener.LocalEndpoint).Port;
        var noModlistGame = new GameServer(new ServerConfig
        {
            Port = 0,
            UdpEncryptionRequired = false,
            TcpEncryptionRequired = false,
            IndexServerEnabled = true,
            IndexServerAddress = "127.0.0.1",
            IndexServerPort = noModlistPort,
            IndexServerTlsEnabled = false,
            IndexServerAllowPlaintext = true,
            RequiredMods = new List<string> { "com.example.ignored" }
        }, new Logger { Min = LogLevel.Error });
        noModlistGame.Start();
        using var noModlistTcp = await noModlistListener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(3));
        noModlistListener.Stop();
        NetworkStream noModlistStream = noModlistTcp.GetStream();
        await noModlistStream.WriteAsync(new W(0).S("Index test server").I(1).S("1.9.9").Framed());
        _ = await ReadRawTcpPacket(noModlistStream);
        var noModlist = await ReadRawTcpPacket(noModlistStream);
        _ = noModlist.body.S();
        _ = noModlist.body.I();
        _ = noModlist.body.B();
        int noModlistAdvertisedPort = noModlist.body.USh();
        byte noModlistEnforcement = noModlist.body.By();
        Check(noModlist.id == 3 && noModlistAdvertisedPort == noModlistGame.Port &&
              noModlistEnforcement == 2 && noModlist.body.Remaining == 0,
              "disabled mod-list enforcement preserves the legacy index-list payload");
        await noModlistGame.StopAsync();
    }

    Section("Object control handoff on room change and disconnect");
    {
        var handoff = new GameServer(new ServerConfig
        {
            Port = 0,
            UdpEncryptionRequired = false,
            TcpEncryptionRequired = false,
            MaxClientCount = 3,
            MaxConnectionsPerIp = 0,
            MaxConnectsPerIpPerMinute = 0,
            BanFile = null
        }, new Logger { Min = LogLevel.Error });
        handoff.Start();

        var (owner, _) = await Join(handoff.Port, "owner", "Handoff");
        var (peer, _) = await Join(handoff.Port, "peer", "Handoff");
        await owner.ExpectTcp(ServerPackets.spawnPlayer);
        Check(!(await owner.ExpectTcp(ServerPackets.updateRequest)).B(),
              "joining peer requests the owner's current objects");
        await owner.SendTcp(new W(ClientPackets.DoneSendingUpdaToDateObjects).I(peer.Id).Framed());
        await peer.SendTcp(new W(ClientPackets.DoneLoadingScene).Framed());

        await owner.SendTcp(new W(ClientPackets.trackedObject)
            .I(-1).S("HandoffObject").I(owner.Id).I(owner.Id).I(-1).I(3)
            .S("Handoff").I(0).B(false).I(99).B(true).Framed());
        var ownerObject = await owner.ExpectTcp(ServerPackets.trackedObject);
        int trackedId = ownerObject.I();
        await peer.ExpectTcp(ServerPackets.trackedObject);
        await peer.SendTcp(new W(ClientPackets.sosigLinkDamage).I(trackedId)
            .Raw(new byte[] { 1, 0x10, 0x20 }).Framed());
        var objectDamage = await owner.ExpectTcp(ServerPackets.sosigLinkDamage);
        Check(objectDamage.I() == trackedId &&
              objectDamage.Bytes.Skip(sizeof(int)).SequenceEqual(new byte[] { 1, 0x10, 0x20 }) &&
              await OnLoop(handoff, () => handoff.ControllerRoutedCounts
                  .GetValueOrDefault((int)ClientPackets.sosigLinkDamage)) == 1,
              "controller-directed object damage works with passthrough disabled");

        await owner.SendTcp(new W(ClientPackets.playerScene).S("Away").Framed());
        var changedControl = await peer.ExpectTcp(ServerPackets.giveObjectControl);
        int changedObjectId = changedControl.I();
        int changedController = changedControl.I();
        int changedDebounceCount = changedControl.I();
        await owner.ExpectTcp(ServerPackets.giveObjectControl);
        var leftRoom = await peer.ExpectTcp(ServerPackets.playerScene);
        Check(changedObjectId == trackedId && changedController == peer.Id && changedDebounceCount == 0 &&
              leftRoom.I() == owner.Id && leftRoom.S() == "Away" &&
              await OnLoop(handoff, () => handoff.Objects.Get(trackedId) is
                  { Controller: 2, Scene: "Handoff", Instance: 0 }),
              "room changes transfer control without moving the tracked object to the new room");

        var (watcher, watcherPackets) = await Join(handoff.Port, "watcher", "Handoff");
        var cachedObject = watcherPackets.Single(packet => packet.id == ServerPackets.trackedObject).r;
        cachedObject.I();
        cachedObject.S();
        cachedObject.I();
        int cachedController = cachedObject.I();
        await owner.ExpectTcp(ServerPackets.spawnPlayer);
        await peer.ExpectTcp(ServerPackets.spawnPlayer);
        Check(!(await peer.ExpectTcp(ServerPackets.updateRequest)).B(),
              "late join asks the current object controller for a fresh snapshot");
        await peer.SendTcp(new W(ClientPackets.DoneSendingUpdaToDateObjects).I(watcher.Id).Framed());
        await watcher.SendTcp(new W(ClientPackets.DoneLoadingScene).Framed());
        Check(cachedController == peer.Id,
              "late-join object snapshots advertise the current controller");
        await watcher.ExpectTcp(ServerPackets.trackedObject);

        peer.Dispose();
        var disconnectedControl = await watcher.ExpectTcp(ServerPackets.giveObjectControl);
        var ownerControlNotice = await owner.ExpectTcp(ServerPackets.giveObjectControl);
        await watcher.ExpectTcp(ServerPackets.clientDisconnect);
        await owner.ExpectTcp(ServerPackets.clientDisconnect);
        Check(ownerControlNotice.I() == trackedId && ownerControlNotice.I() == watcher.Id,
              "all clients receive the control handoff, including clients outside the object room");
        Check(disconnectedControl.I() == trackedId && disconnectedControl.I() == watcher.Id &&
              disconnectedControl.I() == 0 &&
              await OnLoop(handoff, () => handoff.Objects.Get(trackedId)?.Controller) == watcher.Id,
              "disconnect transfers object control to a remaining peer");

        watcher.Dispose();
        var destroyed = await owner.ExpectTcp(ServerPackets.destroyObject);
        Check(destroyed.I() == trackedId && destroyed.B() &&
              await OnLoop(handoff, () => handoff.Objects.Get(trackedId)) == null,
              "last peer leaving destroys the abandoned object for all clients");
        await owner.ExpectTcp(ServerPackets.clientDisconnect);
        await handoff.StopAsync();
        owner.Dispose();
        peer.Dispose();
        watcher.Dispose();
    }

    var cfg = new ServerConfig { Port = 0, UdpEncryptionRequired = false, TcpEncryptionRequired = false, MaxClientCount = 4, MaxConnectionsPerIp = 0, MaxConnectsPerIpPerMinute = 0, BanFile = null, TickRate = 20, HandshakeTimeoutSeconds = 2, ServerName = "Test Server", PassthroughRelay = true, MaxTrackedObjects = 1, MaxObjectCacheBytes = 1024 * 1024, FeatureDataFile = null, AdminPlayerIds = new List<int> { 1 } };
    var server = new GameServer(cfg, log);
    server.Start();
    int port = server.Port;

    Section("Join password");
    {
        var passwordCfg = new ServerConfig
        {
            Port = 0, JoinPassword = "password-test-secret-at-least-16-bytes", MaxConnectionsPerIp = 0,
            JoinChallengeEnabled = true, UdpEncryptionRequired = false,
            TcpEncryptionRequired = false,
            GameTlsCertificatePath = tlsCertificatePath,
            GameTlsCertificatePassword = tlsCertificatePassword,
            MaxConnectsPerIpPerMinute = 0, BanFile = null, HandshakeTimeoutSeconds = 2
        };
        var passwordLog = new Logger { Min = LogLevel.Debug };
        var passwordServer = new GameServer(passwordCfg, passwordLog);
        passwordServer.Start();
        var bad = await TestClient.ConnectAsync(
            passwordServer.Port, useTls: true, trustTestCertificate: true);
        var badWelcome = await bad.ExpectTcp(ServerPackets.welcome);
        var badWelcomeReader = new R(badWelcome.Bytes);
        badWelcomeReader.S();
        bad.Id = badWelcomeReader.I();
        byte[] badProof = System.Security.Cryptography.HMACSHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("wrong-key"),
            System.Text.Encoding.UTF8.GetBytes(ReadJoinChallenge(badWelcome.Bytes)));
        await bad.SendTcp(new W(ClientPackets.welcomeReceived).I(bad.Id).S("bad").S("Sandbox").I(0).I(0).I(0)
            .S(Convert.ToBase64String(badProof)).Framed());
        var badPacket = await TestClient.Next(bad.Tcp, 500);
        Check(badPacket == null || badPacket.Value.id != (int)ServerPackets.connectionComplete,
              "direct join rejects an incorrect join password");
        bad.Dispose();

        var (good, goodGot) = await Join(
            passwordServer.Port, "good", "Sandbox", joinPassword: "password-test-secret-at-least-16-bytes");
        Check(goodGot.Any(x => x.id == ServerPackets.connectionComplete),
              "direct join accepts the configured join password");
        good.Dispose();
        await passwordServer.StopAsync();
        passwordLog.Dispose();
    }

    Section("Secure UDP negotiation and endpoint authentication");
    {
        const string password = "secure-test-password-at-least-16-bytes";
        var secureLogs = new List<string>();
        var secureLog = new Logger { Min = LogLevel.Debug };
        secureLog.Sink = line => { lock (secureLogs) secureLogs.Add(line); };
        var secureServer = new GameServer(new ServerConfig
        {
            Port = 0,
            JoinPassword = password,
            JoinChallengeEnabled = true,
            UdpEncryptionRequired = true,
            GameTlsCertificatePath = tlsCertificatePath,
            GameTlsCertificatePassword = tlsCertificatePassword,
            MaxConnectionsPerIp = 0,
            MaxConnectsPerIpPerMinute = 0,
            BanFile = null
        }, secureLog);
        secureServer.Start();

        var (secureA, _) = await Join(
            secureServer.Port, "secure-a", "SecureRoom", joinPassword: password, bindUdp: false);
        var (secureB, _) = await Join(
            secureServer.Port, "secure-b", "SecureRoom", joinPassword: password);
        secureB.UdpHello();

        using (var attackerUdp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
        {
            var attackerCrypto = UdpSessionCrypto.Derive("different-secure-test-password", secureA.UdpChallenge!);
            byte[] forged = attackerCrypto.EncryptClientDatagram(secureA.Id, State(1).Framed());
            attackerUdp.Send(forged, forged.Length, new IPEndPoint(IPAddress.Loopback, secureServer.Port));
        }
        await Task.Delay(100);
        lock (secureLogs)
            Check(secureLogs.Any(line => line.Contains("reason=secure_authentication")),
                  "server rejects and records a forged same-IP slot claim");
        secureA.SendUdp(State(42).Framed());
        var secureRelay = await secureB.ExpectUdp(ServerPackets.playerState);
        int secureSenderId = secureRelay.I();
        for (int i = 0; i < 35; i++) _ = secureRelay.F();
        Check(secureSenderId == secureA.Id && secureRelay.F() == 42f,
              "invalid same-IP UDP slot claims cannot bind ahead of the authenticated client");

        byte[] tampered = secureA.UdpCrypto!.EncryptClientDatagram(secureA.Id, State(43).Framed());
        tampered[^1] ^= 0x01;
        secureA.SendRawUdp(tampered);
        await Task.Delay(100);
        Check((await secureB.Drain(secureB.Udp, 200)).Count == 0,
              "server does not relay a tampered UDP record");

        byte[] replay = secureA.UdpCrypto.EncryptClientDatagram(secureA.Id, State(44).Framed());
        secureA.SendRawUdp(replay);
        var firstReplayPayload = await secureB.ExpectUdp(ServerPackets.playerState);
        Check(ReadHealth(firstReplayPayload) == 44f, "first authenticated sequence is relayed");
        secureA.SendRawUdp(replay);
        await Task.Delay(100);
        lock (secureLogs)
            Check(secureLogs.Any(line => line.Contains("reason=secure_replay")),
                  "server rejects and records replayed UDP records");

        var unsupported = await TestClient.ConnectAsync(
            secureServer.Port, useTls: true, trustTestCertificate: true);
        var unsupportedWelcome = await unsupported.ExpectTcp(ServerPackets.welcome);
        var unsupportedReader = new R(unsupportedWelcome.Bytes);
        _ = unsupportedReader.S();
        unsupported.Id = unsupportedReader.I();
        await unsupported.SendTcp(new W(ClientPackets.welcomeReceived)
            .I(unsupported.Id).S("unsupported").S("SecureRoom").I(0).I(0).I(0)
            .S(Convert.ToBase64String(System.Security.Cryptography.HMACSHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(password),
                System.Text.Encoding.UTF8.GetBytes(ReadJoinChallenge(unsupportedWelcome.Bytes)))))
            .Framed());
        Check(await unsupported.WaitClosed(1500),
              "server refuses a password-authenticated client without secure transport capability");

        var udpOnly = await TestClient.ConnectAsync(
            secureServer.Port, useTls: true, trustTestCertificate: true);
        var udpOnlyWelcome = await udpOnly.ExpectTcp(ServerPackets.welcome);
        var udpOnlyReader = new R(udpOnlyWelcome.Bytes);
        _ = udpOnlyReader.S();
        udpOnly.Id = udpOnlyReader.I();
        await udpOnly.SendTcp(new W(ClientPackets.welcomeReceived)
            .I(udpOnly.Id).S("udp-only").S("SecureRoom").I(0).I(0).I(0)
            .S(Convert.ToBase64String(System.Security.Cryptography.HMACSHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(password),
                System.Text.Encoding.UTF8.GetBytes(ReadJoinChallenge(udpOnlyWelcome.Bytes)))))
            .S(UdpSessionCrypto.Capability).Framed());
        Check(await udpOnly.WaitClosed(1500),
              "server refuses clients that support secure UDP but not secure TCP");

        var (tamperedTcp, _) = await Join(
            secureServer.Port, "tampered-tcp", "SecureRoom", joinPassword: password);
        byte[] badRecord = tamperedTcp.TcpCrypto!.EncryptClientRecord(
            tamperedTcp.Id, new W(ClientPackets.ping).L(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).Payload());
        badRecord[^1] ^= 0x80;
        var badFrame = new byte[sizeof(int) + badRecord.Length];
        BitConverter.GetBytes(badRecord.Length).CopyTo(badFrame, 0);
        badRecord.CopyTo(badFrame, sizeof(int));
        await tamperedTcp.SendTcpRaw(badFrame);
        Check(await tamperedTcp.WaitClosed(1500),
              "server closes a connection on tampered authenticated TCP data");

        secureA.Dispose();
        secureB.Dispose();
        unsupported.Dispose();
        udpOnly.Dispose();
        tamperedTcp.Dispose();
        await secureServer.StopAsync();
        secureLog.Dispose();
    }

    // ------------------------------------------------------------------------------------------
    Section("Max-health configuration");
    {
        string maxHealthConfigPath = Path.Combine(tlsDirectory!, "max-health.json");
        await File.WriteAllTextAsync(maxHealthConfigPath,
            """
            {
              "Port": 0,
              "TcpEncryptionRequired": false,
              "UdpEncryptionRequired": false,
              "MaxConnectionsPerIp": 0,
              "MaxConnectsPerIpPerMinute": 0,
              "BanFile": null,
              "MaxHealthByInstanceByScene": {
                "Sandbox": {
                  "7": { "Index": 3, "Original": 500.0 }
                }
              }
            }
            """);
        var maxHealthConfig = ServerConfig.Load(maxHealthConfigPath);
        var maxHealthServer = new GameServer(maxHealthConfig, new Logger { Min = LogLevel.Error });
        maxHealthServer.Start();
        var maxHealthClient = await TestClient.ConnectAsync(maxHealthServer.Port);
        var maxHealthWelcome = await maxHealthClient.ExpectTcp(ServerPackets.welcome);
        var r = maxHealthWelcome;
        r.S(); r.I(); r.By();
        r.B(); r.I(); r.I(); r.B();
        int maxHealthCount = r.I();
        bool sandboxMaxHealth = false;
        for (int i = 0; i < maxHealthCount; i++)
        {
            string scene = r.S();
            int instanceCount = r.I();
            for (int j = 0; j < instanceCount; j++)
            {
                int instance = r.I();
                float original = r.F();
                int index = r.I();
                sandboxMaxHealth |= scene == "Sandbox" && instance == 7 &&
                    original == 500f && index == 3;
            }
        }
        Check(sandboxMaxHealth, "welcome includes configured per-scene/per-instance max health");
        maxHealthClient.Dispose();
        await maxHealthServer.StopAsync();
    }

    Section("Handshake: first player");
    var (A, aGot) = await Join(port, "alice", "Sandbox", 0, iff: 1, color: 3, onWelcome: w =>
    {
        Check(w.S().StartsWith("Welcome"), "welcome message");
        Check(w.I() == 1, "first client gets slot 1 (slot 0 is the absent host)");
        Check(w.By() == 20, "tick rate byte");
        Check(!w.B() && w.I() == 1 && w.I() == 0 && w.B(), "colorByIFF/nameplate/radar/radarColor defaults match upstream");
        Check(w.I() == 0 && w.I() == 0 && w.I() == 0 && w.Remaining == 0, "empty max-health / custom-packet / spectator lists, nothing trailing");
    });
    Check(aGot.Count == 2 && aGot[0].id == ServerPackets.connectSync && aGot[1].id == ServerPackets.connectionComplete,
          "after welcomeReceived: connectSync, connectionComplete (no spawns: nobody else here)");
    Check(aGot[0].r.B() == true, "connectSync.inControl = true when alone in the scene");

    Section("Handshake: second player in the same scene");
    var (B, bGot) = await Join(port, "bob", "Sandbox", 0, iff: 2, color: 4);
    Check(B.Id == 2, "second client gets slot 2");
    Check(bGot.Count == 3 && bGot[0].id == ServerPackets.spawnPlayer && bGot[1].id == ServerPackets.connectSync && bGot[2].id == ServerPackets.connectionComplete,
          "newcomer gets: spawnPlayer(existing), connectSync, connectionComplete");
    {
        var s = bGot[0].r;
        Check(s.I() == 1 && s.S() == "alice" && s.S() == "Sandbox" && s.I() == 0 && s.I() == 1 && s.I() == 3 && !s.B(),
              "spawnPlayer carries id/name/scene/instance/IFF/color, join=false");
        Check(bGot[1].r.B() == false, "connectSync.inControl = false when someone is already in the scene");
    }
    {
        var s = await A.ExpectTcp(ServerPackets.spawnPlayer);
        Check(s.I() == 2 && s.S() == "bob" && s.S() == "Sandbox" && s.I() == 0 && s.I() == 2 && s.I() == 4 && s.B(),
              "existing player is told about the newcomer, join=true");
        var request = await A.ExpectTcp(ServerPackets.updateRequest);
        Check(!request.B() && request.I() == 2,
              "existing player receives up-to-date object request for the newcomer");
        await A.SendTcp(new W(ClientPackets.DoneSendingUpdaToDateObjects).I(2).Framed());
        await B.SendTcp(new W(ClientPackets.DoneLoadingScene).Framed());
    }

    Section("Take & Hold sessions");
    {
        await A.SendTcp(new W(ClientPackets.registerCustomPacketType).S("TestCustomPacket").Framed());
        var aCustom = await A.ExpectTcp(ServerPackets.registerCustomPacketType);
        var bCustom = await B.ExpectTcp(ServerPackets.registerCustomPacketType);
        string aHandler = aCustom.S();
        int aIndex = aCustom.I();
        Check(aHandler == "TestCustomPacket" && aIndex >= 0 &&
              bCustom.S() == aHandler && bCustom.I() == aIndex,
              "custom mod packet types are allocated and relayed consistently");

        await A.SendTcp(new W(ClientPackets.registerCustomPacketType).S("TestCustomPacket").Framed());
        await Task.Delay(50);
        Check((await A.Drain(A.Tcp, 150)).Count == 0,
              "duplicate custom packet registration does not allocate a second index");

        var crateCfg = new ServerConfig
        {
            Port = 0,
            TcpEncryptionRequired = false,
            UdpEncryptionRequired = false,
            PassthroughRelay = false,
            MaxConnectionsPerIp = 0,
            MaxConnectsPerIpPerMinute = 0,
            BanFile = null
        };
        var crateServer = new GameServer(crateCfg, new Logger { Min = LogLevel.Error });
        crateServer.Start();
        var (crateA, _) = await Join(crateServer.Port, "crate-a", "Sandbox");
        var (crateB, _) = await Join(crateServer.Port, "crate-b", "Sandbox");
        await crateA.ExpectTcp(ServerPackets.spawnPlayer);
        await OnLoop(crateServer, () =>
        {
            crateServer.Objects.Update(99, crateA.Id, "Sandbox", 0, (int)ServerPackets.trackedObject, Array.Empty<byte>());
            return true;
        });
        await crateA.SendTcp(new W(ClientPackets.shatterableCrateSetHoldingHealth).I(99).Framed());
        Check((await crateB.ExpectTcp(ServerPackets.shatterableCrateSetHoldingHealth)).I() == 99,
              "shatterable crate state works with passthrough disabled");
        await crateB.SendTcp(new W(ClientPackets.shatterableCrateSetHoldingHealth).I(99).Framed());
        await Task.Delay(50);
        var crateAReplies = await crateA.Drain(crateA.Tcp, 100);
        var crateBReplies = await crateB.Drain(crateB.Tcp, 100);
        Check(!crateAReplies.Any(p => p.id == (int)ServerPackets.shatterableCrateSetHoldingHealth) &&
              !crateBReplies.Any(p => p.id == (int)ServerPackets.shatterableCrateSetHoldingHealth),
              "a non-controller cannot spoof shatterable crate state");
        crateA.Dispose();
        crateB.Dispose();
        await crateServer.StopAsync();

        await A.SendTcp(new W(ClientPackets.addInstance).Framed());
        var aInstance = await A.ExpectTcp(ServerPackets.addInstance);
        var bInstance = await B.ExpectTcp(ServerPackets.addInstance);
        int allocatedInstanceA = aInstance.I();
        int allocatedInstanceB = bInstance.I();
        Check(aInstance.Bytes.Length == 4 && bInstance.Bytes.Length == 4 &&
              allocatedInstanceA > 0 && allocatedInstanceB == allocatedInstanceA,
              "standalone H3VR instance creation is allocated and relayed");

        await OnLoop(server, () =>
        {
            server.Objects.Update(99, A.Id, "Sandbox", 0, (int)ServerPackets.trackedObject, Array.Empty<byte>());
            return true;
        });
        await A.SendTcp(new W(ClientPackets.shatterableCrateSetHoldingHealth).I(99).Framed());
        Check((await B.ExpectTcp(ServerPackets.shatterableCrateSetHoldingHealth)).I() == 99,
              "TNH crate holding-health state is relayed");
        await A.SendTcp(new W(ClientPackets.shatterableCrateSetHoldingToken).I(99).Framed());
        Check((await B.ExpectTcp(ServerPackets.shatterableCrateSetHoldingToken)).I() == 99,
              "TNH crate holding-token state is relayed");
        await A.SendTcp(new W(ClientPackets.shatterableCrateSetUsesLoot).I(99).Framed());
        Check((await B.ExpectTcp(ServerPackets.shatterableCrateSetUsesLoot)).I() == 99,
              "TNH crate loot state is relayed");
        await OnLoop(server, () =>
        {
            server.Objects.Remove(99);
            return true;
        });

        await A.SendTcp(new W(ClientPackets.spectatorHost).B(true).Framed());
        var aSpectator = await A.ExpectTcp(ServerPackets.spectatorHost);
        var bSpectator = await B.ExpectTcp(ServerPackets.spectatorHost);
        Check(aSpectator.I() == A.Id && aSpectator.B() &&
              bSpectator.I() == A.Id && bSpectator.B(),
              "spectator-host registration is relayed");

        await B.SendTcp(new W(ClientPackets.requestSpectatorHost).Framed());
        var aAssignment = await A.ExpectTcp(ServerPackets.spectatorHostAssignment);
        var bAssignment = await B.ExpectTcp(ServerPackets.spectatorHostAssignment);
        Check(aAssignment.I() == A.Id && aAssignment.I() == B.Id && !aAssignment.B() &&
              bAssignment.I() == A.Id && bAssignment.I() == B.Id && !bAssignment.B(),
              "an available spectator host is assigned to the requesting controller");

        await B.SendTcp(new W(ClientPackets.spectatorHostOrderTNHHost).B(true).Framed());
        var aOrder = await A.ExpectTcp(ServerPackets.spectatorHostOrderTNHHost);
        Check(aOrder.B(), "spectator-host TNH setup order is delivered to the host");

        await A.SendTcp(new W(ClientPackets.TNHSpectatorHostReady).I(1).Framed());
        var bReady = await B.ExpectTcp(ServerPackets.TNHSpectatorHostReady);
        Check(bReady.I() == 1, "spectator-host ready is delivered to the controller");

        await B.SendTcp(new W(ClientPackets.spectatorHostStartTNH).I(A.Id).Framed());
        Check((await A.ExpectTcp(ServerPackets.spectatorHostStartTNH)).Bytes.Length == 0,
              "spectator-host start is delivered to the assigned host");

        await B.SendTcp(new W(ClientPackets.unassignSpectatorHost).Framed());
        var aUnassigned = await A.ExpectTcp(ServerPackets.unassignSpectatorHost);
        Check(aUnassigned.Bytes.Length == 0, "unassigning a spectator host returns the host");

        await A.SendTcp(new W(ClientPackets.addTNHInstance)
            .I(A.Id).B(true).I(1).I(2).I(3).I(4).I(5).I(6).I(7).I(8).I(9).I(10).I(1234)
            .S("TestLevel").Framed());

        var aAdd = await A.ExpectTcp(ServerPackets.addTNHInstance);
        int tnhInstance = aAdd.I();
        Check(tnhInstance > 0 && aAdd.B() && aAdd.I() == 1 && aAdd.I() == 2 &&
              aAdd.I() == 3 && aAdd.I() == 4, "TNH instance is allocated and its snapshot is returned");
        Check(allocatedInstanceA != tnhInstance,
              "standalone and TNH instances share a collision-free ID namespace");
        var bAdd = await B.ExpectTcp(ServerPackets.addTNHInstance);
        Check(bAdd.I() == tnhInstance, "TNH instance snapshot is relayed to peers");

        await A.SendTcp(new W(ClientPackets.addTNHCurrentlyPlaying).I(tnhInstance).Framed());
        var aController = await A.ExpectTcp(ServerPackets.setTNHController);
        var bController = await B.ExpectTcp(ServerPackets.setTNHController);
        var aPlaying = await A.ExpectTcp(ServerPackets.addTNHCurrentlyPlaying);
        var bPlaying = await B.ExpectTcp(ServerPackets.addTNHCurrentlyPlaying);
        Check(aController.I() == tnhInstance && aController.I() == A.Id &&
              bController.I() == tnhInstance && bController.I() == A.Id &&
              aPlaying.I() == A.Id && aPlaying.I() == tnhInstance &&
              bPlaying.I() == A.Id && bPlaying.I() == tnhInstance,
              "player joins the active TNH membership");

        await B.SendTcp(new W(ClientPackets.addTNHCurrentlyPlaying).I(tnhInstance).Framed());
        var aBPlaying = await A.ExpectTcp(ServerPackets.addTNHCurrentlyPlaying);
        var bBPlaying = await B.ExpectTcp(ServerPackets.addTNHCurrentlyPlaying);
        Check(aBPlaying.I() == B.Id && aBPlaying.I() == tnhInstance &&
              bBPlaying.I() == B.Id && bBPlaying.I() == tnhInstance,
              "second player joins the same active TNH membership");

        await B.SendTcp(new W(ClientPackets.TNHHoldBeginChallenge).I(tnhInstance).B(false).Framed());
        var challengeRequest = await A.ExpectTcp(ServerPackets.TNHHoldBeginChallenge);
        Check(challengeRequest.I() == tnhInstance && !challengeRequest.B() &&
              await OnLoop(server, () => !server.TNHSessions[tnhInstance].HoldOngoing) &&
              (await B.Drain(B.Tcp, 100)).Count == 0,
              "non-controller hold challenge requests are routed only to the controller");

        await B.SendTcp(new W(ClientPackets.TNHHostStartHold).I(tnhInstance).Framed());
        Check((await A.ExpectTcp(ServerPackets.TNHHostStartHold)).I() == tnhInstance &&
              await OnLoop(server, () => !server.TNHSessions[tnhInstance].HoldOngoing) &&
              (await B.Drain(B.Tcp, 100)).Count == 0,
              "non-controller start-hold requests do not mutate or broadcast authoritative state");

        await A.SendTcp(new W(ClientPackets.requestTNHInit).I(tnhInstance).Framed());
        var aInitializer = await A.ExpectTcp(ServerPackets.TNHInitializer);
        var bInitializer = await B.ExpectTcp(ServerPackets.TNHInitializer);
        Check(aInitializer.I() == tnhInstance && aInitializer.I() == A.Id &&
              bInitializer.I() == tnhInstance && bInitializer.I() == A.Id,
              "first TNH initializer request assigns the requesting player");

        await A.SendTcp(new W(ClientPackets.TNHInit).I(tnhInstance).Framed());
        var aInitComplete = await A.ExpectTcp(ServerPackets.TNHInitializer);
        var bInitComplete = await B.ExpectTcp(ServerPackets.TNHInitializer);
        Check(aInitComplete.I() == tnhInstance && aInitComplete.I() == A.Id &&
              bInitComplete.I() == tnhInstance && bInitComplete.I() == A.Id,
              "the assigned TNH initializer broadcasts initialization completion");

        await A.SendTcp(new W(ClientPackets.setTNHProgression).I(2).I(tnhInstance).Framed());
        Check((await A.ExpectTcp(ServerPackets.setTNHProgression)).I() == 2 &&
              (await B.ExpectTcp(ServerPackets.setTNHProgression)).I() == 2,
              "TNH settings are updated and relayed");

        await A.SendTcp(new W(ClientPackets.TNHSetLevel).I(tnhInstance).I(3).Framed());
        var bLevel = await B.ExpectTcp(ServerPackets.TNHSetLevel);
        Check((await A.ExpectTcp(ServerPackets.TNHSetLevel)).I() == tnhInstance &&
              bLevel.I() == tnhInstance,
              "TNH level changes are relayed");

        await A.SendTcp(new W(ClientPackets.TNHSetPhaseTake).I(tnhInstance).I(4).I(2).I(1).I(5).B(false).Framed());
        var aTake = await A.ExpectTcp(ServerPackets.TNHSetPhaseTake);
        var bTake = await B.ExpectTcp(ServerPackets.TNHSetPhaseTake);
        Check(aTake.I() == tnhInstance && aTake.I() == 4 && aTake.I() == 2 &&
              aTake.I() == 1 && aTake.I() == 5 && !aTake.B(),
              "Take phase and active supply points are relayed");
        Check(bTake.I() == tnhInstance && bTake.I() == 4,
              "Take phase is relayed to the peer");

        await A.SendTcp(new W(ClientPackets.TNHHoldPointBeginAnalyzing).I(tnhInstance).F(12.5f).By(2)
            .V(1, 2, 3).V(4, 5, 6).Framed());
        var aAnalyze = await A.ExpectTcp(ServerPackets.TNHHoldPointBeginAnalyzing);
        var bAnalyze = await B.ExpectTcp(ServerPackets.TNHHoldPointBeginAnalyzing);
        Check(aAnalyze.I() == tnhInstance && aAnalyze.F() == 12.5f &&
              aAnalyze.By() == 2 && aAnalyze.F() == 1 && aAnalyze.F() == 2 &&
              aAnalyze.F() == 3,
              "hold analysis countdown and warp positions are relayed");
        Check(bAnalyze.I() == tnhInstance && bAnalyze.F() == 12.5f,
              "hold analysis is relayed to the peer");

        await A.SendTcp(new W(ClientPackets.TNHHoldPointRaiseBarriers).I(tnhInstance).I(2).I(3).I(7).I(1).I(4).Framed());
        var aBarriers = await A.ExpectTcp(ServerPackets.TNHHoldPointRaiseBarriers);
        var bBarriers = await B.ExpectTcp(ServerPackets.TNHHoldPointRaiseBarriers);
        Check(aBarriers.I() == tnhInstance && aBarriers.I() == 2 &&
              aBarriers.I() == 3 && aBarriers.I() == 7 &&
              aBarriers.I() == 1 && aBarriers.I() == 4,
              "raised barriers and prefab indices are relayed");
        Check(bBarriers.I() == tnhInstance && bBarriers.I() == 2,
              "raised barriers are relayed to the peer");

        await A.SendTcp(new W(ClientPackets.TNHPlayerDied).I(tnhInstance).I(A.Id).Framed());
        Check((await A.ExpectTcp(ServerPackets.TNHPlayerDied)).I() == tnhInstance &&
              (await B.ExpectTcp(ServerPackets.TNHPlayerDied)).I() == tnhInstance,
              "TNH player death is relayed");

        await A.SendTcp(new W(ClientPackets.TNHAddTokens).I(tnhInstance).I(25).Framed());
        var aTokens = await A.ExpectTcp(ServerPackets.TNHAddTokens);
        var bTokens = await B.ExpectTcp(ServerPackets.TNHAddTokens);
        Check(aTokens.I() == tnhInstance && aTokens.I() == 25 &&
              bTokens.I() == tnhInstance && bTokens.I() == 25,
              "TNH scored-token updates are relayed");

        await A.SendTcp(new W(ClientPackets.TNHSetPhaseComplete).I(tnhInstance).Framed());
        var aComplete = await A.ExpectTcp(ServerPackets.TNHSetPhaseComplete);
        var bComplete = await B.ExpectTcp(ServerPackets.TNHSetPhaseComplete);
        Check(aComplete.I() == tnhInstance && bComplete.I() == tnhInstance,
              "TNH run completion is relayed");

        await A.SendTcp(new W(ClientPackets.resetTNH).I(tnhInstance).Framed());
        Check((await A.ExpectTcp(ServerPackets.resetTNH)).I() == tnhInstance &&
              (await B.ExpectTcp(ServerPackets.resetTNH)).I() == tnhInstance,
              "TNH reset is relayed");

        var (C, _) = await Join(port, "charlie", "Sandbox", 0);
        var initList = await C.ExpectTcp(ServerPackets.initTNHInstances);
        int snapshotCount = initList.I();
        bool fullSnapshotValid = snapshotCount > 0;
        for (int i = 0; i < snapshotCount; i++)
        {
            int snapshotInstance = initList.I();
            _ = initList.B();
            for (int setting = 0; setting < 11; setting++) _ = initList.I();
            _ = initList.S();
            int playerCount = initList.I();
            for (int player = 0; player < playerCount; player++) _ = initList.I();
            _ = initList.I();
            _ = initList.I();
            int activeCount = initList.I();
            for (int player = 0; player < activeCount; player++) _ = initList.I();
            int playedCount = initList.I();
            for (int player = 0; player < playedCount; player++) _ = initList.I();
            int deadCount = initList.I();
            for (int player = 0; player < deadCount; player++) _ = initList.I();
            _ = initList.I();
            _ = initList.B();
            _ = initList.I();
            _ = initList.I();
            _ = initList.Sh();
            int supplyCount = initList.I();
            for (int supply = 0; supply < supplyCount; supply++) _ = initList.I();
            int barrierCount = initList.I();
            for (int barrier = 0; barrier < barrierCount; barrier++) _ = initList.I();
            int prefabCount = initList.I();
            for (int prefab = 0; prefab < prefabCount; prefab++) _ = initList.I();
            fullSnapshotValid &= snapshotInstance == tnhInstance;
        }
        Check(fullSnapshotValid, "late join receives the full existing TNH session snapshot");
        Check((await C.ExpectTcp(ServerPackets.addInstance)).I() == allocatedInstanceA,
              "late join receives the existing standalone instance");
        await A.ExpectTcp(ServerPackets.spawnPlayer);
        await B.ExpectTcp(ServerPackets.spawnPlayer);
        await A.ExpectTcp(ServerPackets.updateRequest);
        await B.ExpectTcp(ServerPackets.updateRequest);

        await C.SendTcp(new W(ClientPackets.addTNHCurrentlyPlaying).I(tnhInstance).Framed());
        Check((await A.ExpectTcp(ServerPackets.addTNHCurrentlyPlaying)).I() == C.Id &&
              (await B.ExpectTcp(ServerPackets.addTNHCurrentlyPlaying)).I() == C.Id &&
              (await C.ExpectTcp(ServerPackets.addTNHCurrentlyPlaying)).I() == C.Id,
              "late join can enter the active TNH membership");

        await A.SendTcp(new W(ClientPackets.setTNHController).I(tnhInstance).I(A.Id).Framed());
        Check((await A.ExpectTcp(ServerPackets.setTNHController)).I() == tnhInstance &&
              (await B.ExpectTcp(ServerPackets.setTNHController)).I() == tnhInstance &&
              (await C.ExpectTcp(ServerPackets.setTNHController)).I() == tnhInstance,
              "TNH host may assign the active controller");

        await C.SendTcp(new W(ClientPackets.setTNHController).I(tnhInstance).I(C.Id).Framed());
        await C.SendTcp(new W(ClientPackets.setTNHProgression).I(99).I(tnhInstance).Framed());
        await C.SendTcp(new W(ClientPackets.TNHAddTokens).I(tnhInstance).I(50).Framed());
        await C.SendTcp(new W(ClientPackets.resetTNH).I(tnhInstance).Framed());
        await C.SendTcp(new W(ClientPackets.requestTNHInit).I(tnhInstance).Framed());
        await C.SendTcp(new W(ClientPackets.TNHInit).I(tnhInstance).Framed());
        await Task.Delay(50);
        Check(await OnLoop(server, () =>
                  server.TNHSessions[tnhInstance].Controller == A.Id &&
                  server.TNHSessions[tnhInstance].ProgressionSetting == 2 &&
                  server.TNHSessions[tnhInstance].TokenCount == 0 &&
                  server.TNHSessions[tnhInstance].Initializer == -1 &&
                  !server.TNHSessions[tnhInstance].InitializationRequested) &&
              (await A.Drain(A.Tcp, 100)).Count == 0 &&
              (await B.Drain(B.Tcp, 100)).Count == 0 &&
              (await C.Drain(C.Tcp, 100)).Count == 0,
              "non-host members cannot change the controller, settings, tokens, reset, or initialization");

        await A.SendTcp(new W(ClientPackets.TNHPlayerDied).I(tnhInstance).I(A.Id).Framed());
        await A.ExpectTcp(ServerPackets.TNHPlayerDied);
        await B.ExpectTcp(ServerPackets.TNHPlayerDied);
        await C.ExpectTcp(ServerPackets.TNHPlayerDied);
        await C.SendTcp(new W(ClientPackets.reviveTNHPlayer).I(A.Id).I(tnhInstance).Framed());
        await Task.Delay(50);
        Check(await OnLoop(server, () => server.TNHSessions[tnhInstance].Dead.Contains(A.Id)) &&
              (await A.Drain(A.Tcp, 100)).Count == 0 &&
              (await B.Drain(B.Tcp, 100)).Count == 0 &&
              (await C.Drain(C.Tcp, 100)).Count == 0,
              "non-controller members cannot revive another TNH player");

        await A.SendTcp(new W(ClientPackets.reviveTNHPlayer).I(A.Id).I(tnhInstance).Framed());
        var aRevived = await A.ExpectTcp(ServerPackets.reviveTNHPlayer);
        var bRevived = await B.ExpectTcp(ServerPackets.reviveTNHPlayer);
        var cRevived = await C.ExpectTcp(ServerPackets.reviveTNHPlayer);
        Check(aRevived.I() == A.Id && aRevived.I() == tnhInstance &&
              bRevived.I() == A.Id && bRevived.I() == tnhInstance &&
              cRevived.I() == A.Id && cRevived.I() == tnhInstance,
              "players may report their own TNH revival");

        await A.SendTcp(new W(ClientPackets.addTNHInstance)
            .I(A.Id).B(false).I(1).I(2).I(3).I(4).I(5).I(6).I(7).I(8).I(9).I(10).I(1234)
            .S("PrivateLevel").Framed());
        int privateInstance = (await A.ExpectTcp(ServerPackets.addTNHInstance)).I();
        Check((await B.ExpectTcp(ServerPackets.addTNHInstance)).I() == privateInstance &&
              (await C.ExpectTcp(ServerPackets.addTNHInstance)).I() == privateInstance,
              "private TNH session is announced to connected clients");

        await A.SendTcp(new W(ClientPackets.addTNHCurrentlyPlaying).I(privateInstance).Framed());
        Check((await A.ExpectTcp(ServerPackets.setTNHController)).I() == privateInstance &&
              (await B.ExpectTcp(ServerPackets.setTNHController)).I() == privateInstance &&
              (await C.ExpectTcp(ServerPackets.setTNHController)).I() == privateInstance &&
              (await A.ExpectTcp(ServerPackets.addTNHCurrentlyPlaying)).I() == A.Id &&
              (await B.ExpectTcp(ServerPackets.addTNHCurrentlyPlaying)).I() == A.Id &&
              (await C.ExpectTcp(ServerPackets.addTNHCurrentlyPlaying)).I() == A.Id,
              "private TNH host starts the session");

        await C.SendTcp(new W(ClientPackets.addTNHCurrentlyPlaying).I(privateInstance).Framed());
        await Task.Delay(50);
        Check(await OnLoop(server, () =>
                  !server.TNHSessions[privateInstance].PlayerIds.Contains(C.Id) &&
                  !server.TNHSessions[privateInstance].CurrentlyPlaying.Contains(C.Id)) &&
              (await A.Drain(A.Tcp, 100)).Count == 0 &&
              (await B.Drain(B.Tcp, 100)).Count == 0 &&
              (await C.Drain(C.Tcp, 100)).Count == 0,
              "closed TNH sessions reject members attempting to join after the host starts");

        C.Dispose();
        await A.ExpectTcp(ServerPackets.clientDisconnect);
        await B.ExpectTcp(ServerPackets.clientDisconnect);

        await A.SendTcp(new W(ClientPackets.TNHSetPhase).I(-999).Sh(1).Framed());
        await Task.Delay(50);
        Check((await A.Drain(A.Tcp, 150)).Count == 0,
              "unknown TNH instances and duplicate state are rejected safely");
    }

    // ------------------------------------------------------------------------------------------
    Section("Side-mod feature protocol");
    {
        int featureInstance = await OnLoop(server, () => server.TNHSessions.Keys.First());
        foreach (string handler in new[]
        {
            "h3mp.feature.protocol",
            "h3mp.feature.chat",
            "h3mp.feature.run.submit",
            "h3mp.feature.profile.request",
            "h3mp.feature.profile",
            "h3mp.feature.leaderboard.request",
            "h3mp.feature.leaderboard",
            "h3mp.feature.party.invite",
            "h3mp.feature.party.accept",
            "h3mp.feature.party",
            "h3mp.feature.overlay.request",
            "h3mp.feature.overlay",
            "h3mp.feature.dynamic.settings",
            "h3mp.feature.session.pause",
            "h3mp.feature.session.reset",
            "h3mp.feature.loadout.save",
            "h3mp.feature.loadout.request",
            "h3mp.feature.loadout"
        })
        {
            await A.SendTcp(new W(ClientPackets.registerCustomPacketType).S(handler).Framed());
            var registration = await A.ExpectTcp(ServerPackets.registerCustomPacketType);
            Check(registration.S() == handler,
                  $"side-mod feature handler '{handler}' is registered");
            await B.ExpectTcp(ServerPackets.registerCustomPacketType);
        }

        await A.SendTcp(new W(-1).S("h3mp.feature.protocol").S("2.3.0").S("2.3").Framed());
        var protocol = await TestClient.Next(A.Tcp, 1000);
        Check(protocol is { } && protocol.Value.id < -1,
              "side-mod protocol negotiation returns a custom response");
        if (protocol is { } protocolResponse)
        {
            var r = new R(protocolResponse.body);
            Check(r.B() && r.S() == "2.3",
                  "side-mod protocol negotiation accepts the matching version");
        }

        await A.SendTcp(new W(-1).S("h3mp.feature.chat").S("hold the line").Framed());
        var chatA = await TestClient.Next(A.Tcp, 1000);
        var chatB = await TestClient.Next(B.Tcp, 1000);
        Check(chatA is null && chatB is { },
              "room chat is broadcast to peers without echoing to the sender");

        await A.SendTcp(new W(-1).S("h3mp.feature.run.submit")
            .S("run-1").I(featureInstance).I(12).I(1).I(3).I(25).L(900000).B(true).Framed());
        var run = await TestClient.Next(A.Tcp, 1000);
        Check(run is { } && run.Value.id < -1,
              "server-authoritative run summary is accepted");
        await A.SendTcp(new W(-1).S("h3mp.feature.run.submit")
            .S("run-1").I(featureInstance).I(12).I(1).I(3).I(25).L(900000).B(true).Framed());
        var duplicate = await TestClient.Next(A.Tcp, 1000);
        Check(duplicate is { } && duplicate.Value.id < -1,
              "duplicate run summaries receive a negative custom response");

        await A.SendTcp(new W(-1).S("h3mp.feature.profile.request").Framed());
        var profile = await TestClient.Next(A.Tcp, 1000);
        Check(profile is { } && profile.Value.id < -1,
              "player profiles are available through the feature protocol");

        await A.SendTcp(new W(-1).S("h3mp.feature.overlay.request").I(featureInstance).Framed());
        var overlay = await TestClient.Next(A.Tcp, 1000);
        Check(overlay is { } && overlay.Value.id < -1,
              "TNH overlay snapshots are available through the feature protocol");

        await A.SendTcp(new W(-1).S("h3mp.feature.session.pause").I(featureInstance).B(true).Framed());
        var pausedOverlay = await TestClient.Next(A.Tcp, 1000);
        Check(pausedOverlay is { } && pausedOverlay.Value.id < -1,
              "TNH hosts can pause sessions through the feature protocol");
        _ = await TestClient.Next(B.Tcp, 1000);

        await B.SendTcp(new W(-1).S("h3mp.feature.party.invite").I(A.Id).S("test party").Framed());
        await B.SendTcp(new W(-1).S("h3mp.feature.admin.ban").I(A.Id).S("unauthorized").Framed());
        await Task.Delay(100);
        await B.SendTcp(new W(ClientPackets.ping).L(9901).Framed());
        var pingResponse = await B.ExpectTcp(ServerPackets.ping);
        Check(pingResponse.L() == 9901 &&
              await OnLoop(server, () => server.Bans.Count == 0),
              "party leaders cannot acquire server kick/ban authority");

        await A.SendTcp(new W(-1).S("h3mp.feature.run.submit")
            .S("run-overflow").I(featureInstance).I(int.MaxValue).I(1).I(1).I(1).L(1000).B(true).Framed());
        var invalidRun = await TestClient.Next(A.Tcp, 1000);
        Check(invalidRun is { } && invalidRun.Value.id < -1,
              "run summaries reject impossible out-of-range statistics");

        for (int i = 0; i < 80; i++)
        {
            await A.SendTcp(new W(ClientPackets.registerCustomPacketType).S($"test.feature.{i}").Framed());
        }
        await Task.Delay(100);
        bool boundedRegistry = await OnLoop(server, () => server.RegisteredCustomPacketTypes.Count <= 64);
        Check(boundedRegistry, "custom packet registration is globally bounded");
        await A.Drain(A.Tcp, 100);
        await B.Drain(B.Tcp, 100);
    }
    await Task.Delay(200);   // let both UDP endpoints bind

    // ------------------------------------------------------------------------------------------
    Section("Player state relay (UDP)");
    {
        var st = State(77f);
        A.SendUdp(st.Framed());
        var r = await B.ExpectUdp(ServerPackets.playerState);
        Check(r.I() == 1, "relayed packet is stamped with sender id");
        Check(r.F() == 1 && r.F() == 2 && r.F() == 3, "position preserved");
        Check(r.Bytes[4..].SequenceEqual(st.Payload()[4..]), "body relayed byte-for-byte");
        Check((await A.Drain(A.Udp, 300)).Count == 0, "sender does not receive its own state");
        Check(A.BadUdpFraming == 0 && B.BadUdpFraming == 0, "UDP batch framing valid");
    }

    Section("UDP coalescing (latest pose wins per tick)");
    {
        for (int i = 1; i <= 6; i++) A.SendUdpBatched(State(i).Framed());
        var got = await B.Drain(B.Udp, 400);
        Check(got.Count >= 1 && got.Count <= 3, $"6 rapid states collapsed to {got.Count} delivered");
        Check(got.Count > 0 && ReadHealth(new R(got[^1].body)) == 6f, "the newest state is the one delivered");
    }

    // ------------------------------------------------------------------------------------------
    Section("Client-style batched uploads (what the real mod sends)");
    {
        A.SendUdpBatched(State(55f).Framed(), new W(ClientPackets.ping).L(31337).Framed());
        Check(ReadHealth(await B.ExpectUdp(ServerPackets.playerState)) == 55f, "player state inside a client batch is relayed");
        Check((await A.ExpectTcp(ServerPackets.ping)).L() == 31337, "every item in a batch is dispatched");

        A.SendUdpBatched(new W(ClientPackets.batchedPacket).Framed());               // batch nested in a batch
        A.SendUdp(new W(ClientPackets.batchedPacket).I(9999).Raw(new byte[] { 1, 2 }).Framed());   // item length lies
        await Task.Delay(250);
        bool nested, badLen;
        lock (logLines)
        {
            nested = logLines.Any(l => l.Contains("Malformed batchedPacket") && l.Contains("nested"));
            badLen = logLines.Any(l => l.Contains("Malformed batchedPacket") && l.Contains("bad batch item length"));
        }
        Check(nested, "nested batch is rejected");
        Check(badLen, "batch item with a lying length is rejected");
        A.SendUdpBatched();
        await Task.Delay(50);
        bool loggedEmptyBatch;
        lock (logLines)
            loggedEmptyBatch = logLines.Any(l => l.Contains("packet in UDP client=1 id=189 name=batchedPacket bytes=4"));
        Check(!loggedEmptyBatch, "empty UDP keepalive batches do not flood Debug logs");
        await A.SendTcp(new W(ClientPackets.ping).L(1).Framed());
        Check((await A.ExpectTcp(ServerPackets.ping)).L() == 1, "connection survives malformed batches");
        await B.Drain(B.Udp, 100);
    }

    // ------------------------------------------------------------------------------------------
    Section("Scene/instance routing");
    {
        await A.SendTcp(new W(ClientPackets.playerScene).S("Arena").Framed());
        var r = await B.ExpectTcp(ServerPackets.playerScene);
        Check(r.I() == 1 && r.S() == "Arena", "other player is told of the scene change");
        A.SendUdpBatched(State(1).Framed());
        Check((await B.Drain(B.Udp, 300)).Count == 0, "states no longer reach players in a different scene");

        await B.SendTcp(new W(ClientPackets.playerScene).S("Arena").Framed());
        var r2 = await A.ExpectTcp(ServerPackets.playerScene);
        Check(r2.I() == 2 && r2.S() == "Arena", "scene change relayed the other way");
        var sceneRequest = await A.ExpectTcp(ServerPackets.updateRequest);
        Check(!sceneRequest.B() && sceneRequest.I() == 2, "new room member triggers an up-to-date object request");
        await A.SendTcp(new W(ClientPackets.DoneSendingUpdaToDateObjects).I(2).Framed());
        A.SendUdpBatched(State(2).Framed());
        await B.ExpectUdp(ServerPackets.playerState);
        Check(true, "states flow again once both are in the same scene");

        await B.SendTcp(new W(ClientPackets.playerInstance).I(7).B(false).Framed());
        var ri = await A.ExpectTcp(ServerPackets.playerInstance);
        Check(ri.I() == 2 && ri.I() == 7, "instance change relayed");
        A.SendUdpBatched(State(3).Framed());
        Check((await B.Drain(B.Udp, 300)).Count == 0, "states don't cross instances");
        await A.SendTcp(new W(ClientPackets.playerInstance).I(7).B(false).Framed());
        var ai = await B.ExpectTcp(ServerPackets.playerInstance);
        Check(ai.I() == 1 && ai.I() == 7, "instance change relayed to the other room member");
        var instanceRequest = await B.ExpectTcp(ServerPackets.updateRequest);
        Check(!instanceRequest.B() && instanceRequest.I() == 1, "instance change requests up-to-date objects");
        await B.SendTcp(new W(ClientPackets.DoneSendingUpdaToDateObjects).I(1).Framed());
        A.SendUdpBatched(State(4).Framed());
        await B.ExpectUdp(ServerPackets.playerState);
        Check(true, "states flow again once instances match");

        await A.SendTcp(new W(ClientPackets.sosigPickupItem).I(432).Framed());
        var pickup = await B.ExpectTcp(ServerPackets.sosigPickUpItem);
        Check(pickup.I() == 432, "case-variant client/server packet names map to the matching server packet ID");

        var inRoom = await OnLoop(server, () => server.Rooms.In("Arena", 7).OrderBy(x => x).ToArray());
        Check(inRoom.SequenceEqual(new[] { 1, 2 }), "server room index: both players in (Arena, 7)");
        Check(!await OnLoop(server, () => server.Rooms.AnyoneInScene("Sandbox")), "old scene emptied from the index");
    }

    Section("IFF / color / ping");
    {
        await A.SendTcp(new W(ClientPackets.playerIFF).I(3).Framed());
        var r = await B.ExpectTcp(ServerPackets.playerIFF);
        Check(r.I() == 1 && r.I() == 3, "IFF change relayed");

        await A.SendTcp(new W(ClientPackets.playerColor).I(1).I(5).Framed());
        var c = await B.ExpectTcp(ServerPackets.playerColor);
        Check(c.I() == 1 && c.I() == 5, "own color change relayed");

        await A.SendTcp(new W(ClientPackets.playerColor).I(2).I(9).Framed());
        Check((await B.Drain(B.Tcp, 300)).Count == 0, "a client cannot recolor someone else");

        await A.SendTcp(new W(ClientPackets.ping).L(123456789).Framed());
        Check((await A.ExpectTcp(ServerPackets.ping)).L() == 123456789, "ping echoes the client timestamp");

        await A.SendTcp(new W(ClientPackets.ping).L(111).I(1).Framed());
        await A.SendTcp(new W(ClientPackets.ping).L(222).Framed());
        Check((await A.ExpectTcp(ServerPackets.ping)).L() == 222,
              "ping packets with trailing fields are rejected instead of misparsed");
    }

    Section("Tracked object registration");
    {
        await A.SendTcp(new W(ClientPackets.trackedObject)
            .I(-1).S("OversizedObject").I(A.Id).I(A.Id).I(-1).I(16)
            .S("Arena").I(7).B(false).I(1233).B(true).Raw(new byte[1024 * 1024]).Framed());
        await Task.Delay(50);
        Check(await OnLoop(server, () => server.Objects.Count) == 0 &&
              (await A.Drain(A.Tcp, 100)).Count == 0 &&
              (await B.Drain(B.Tcp, 100)).Count == 0,
              "tracked-object payloads above the cache byte cap are not retained or relayed");

        var request = new W(ClientPackets.trackedObject)
            .I(-1).S("ExampleObject").I(A.Id).I(A.Id).I(-1).I(17)
            .S("Arena").I(7).B(false).I(1234).B(true)
            .Raw(new byte[] { 0xAB, 0xCD });
        byte[] expected = request.Payload()[4..];

        await A.SendTcp(request.Framed());
        var ownerObject = await A.ExpectTcp(ServerPackets.trackedObject);
        int trackedId = ownerObject.I();
        BinaryPrimitives.WriteInt32LittleEndian(expected, trackedId);
        Check(trackedId == 99 && ownerObject.Bytes.SequenceEqual(expected),
              "creator receives the upstream-compatible server ID while retaining its local waiting index and payload");

        var peerObject = await B.ExpectTcp(ServerPackets.trackedObject);
        Check(peerObject.Bytes.SequenceEqual(expected), "object registration is relayed to peers in the same scene and instance");

        await B.SendTcp(new W(ClientPackets.trackedObject)
            .I(-1).S("SpoofedObject").I(B.Id).I(A.Id).I(-1).I(18)
            .S("Arena").I(7).B(false).I(1235).B(true).Framed());
        await Task.Delay(100);
        Check(await OnLoop(server, () => server.Objects.Count) == 1 &&
              (await A.Drain(A.Tcp, 100)).Count == 0,
              "client cannot register an object owned by another player");

        await A.SendTcp(new W(ClientPackets.trackedObject)
            .I(-1).S("OverLimitObject").I(A.Id).I(A.Id).I(-1).I(19)
            .S("Arena").I(7).B(false).I(1236).B(true).Framed());
        await Task.Delay(50);
        Check(await OnLoop(server, () => server.Objects.Count) == 1 &&
              (await A.Drain(A.Tcp, 100)).Count == 0,
              "server refuses new tracked objects after its configured cache limit");

        const int batteryTrackedId = 100;
        await OnLoop(server, () =>
        {
            server.Objects.Update(
                batteryTrackedId, A.Id, "Arena", 7, (int)ServerPackets.trackedObject, Array.Empty<byte>());
            return true;
        });

        var cached = await OnLoop(server, () => server.Objects.Get(trackedId));
        bool replayClearsLocalIndex = false;
        if (cached is not null)
        {
            var replay = Packet.Parse(cached.LastPacket);
            replay.ReadInt();
            replay.ReadString();
            replay.ReadInt();
            replay.ReadInt();
            replay.ReadInt();
            replayClearsLocalIndex = replay.ReadInt() == -1;
        }
        Check(cached is { Controller: 1, Scene: "Arena", Instance: 7 } && replayClearsLocalIndex,
              "replay cache records the object without the creator-specific local tracked ID");

        var firePacket = new W(ClientPackets.weaponFire).I(trackedId)
            .Sh(1).Sh(2).By(1).V(1, 2, 3).V(4, 5, 6).I(3).Framed();
        await A.SendTcp(firePacket);
        var weapon = await B.ExpectTcp(ServerPackets.weaponFire);
        Check(weapon.I() == trackedId && weapon.Sh() == 1 && weapon.Sh() == 2 &&
              weapon.By() == 1 && weapon.F() == 1 && weapon.F() == 2 && weapon.F() == 3 &&
              weapon.F() == 4 && weapon.F() == 5 && weapon.F() == 6 &&
              weapon.I() == 3 && weapon.Remaining == 0 &&
              (await A.Drain(A.Tcp, 100)).Count == 0,
              "tracked weapon fire is relayed to the room without echoing to its owner");
        await B.SendTcp(firePacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof tracked weapon fire");
        await A.SendTcp(new W(ClientPackets.weaponFire).I(trackedId)
            .Sh(1).Sh(2).By(1).V(float.NaN, 2, 3).V(4, 5, 6).I(3).Framed());
        Check((await B.Drain(B.Tcp, 100)).Count == 0,
              "weapon fire with non-finite vectors is rejected");

        var remoteGunPacket = new W(ClientPackets.remoteGunChamber).I(trackedId).Sh(10).Sh(11).Framed();
        await A.SendTcp(remoteGunPacket);
        var remoteGun = await B.ExpectTcp(ServerPackets.remoteGunChamber);
        Check(remoteGun.I() == trackedId && remoteGun.Sh() == 10 && remoteGun.Sh() == 11 &&
              remoteGun.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
              "tracked remote-gun chamber updates are relayed without echoing to their owner");
        await B.SendTcp(remoteGunPacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof tracked remote-gun chamber updates");
        await A.SendTcp(new W(ClientPackets.remoteGunChamber).I(trackedId).Sh(10).Sh(11).By(1).Framed());
        Check((await B.Drain(B.Tcp, 100)).Count == 0,
              "malformed remote-gun chamber updates are rejected");

        var chamberRoundPacket = new W(ClientPackets.chamberRound).I(trackedId).Sh(12).By(3).Framed();
        await A.SendTcp(chamberRoundPacket);
        var chamberRound = await B.ExpectTcp(ServerPackets.chamberRound);
        Check(chamberRound.I() == trackedId && chamberRound.Sh() == 12 &&
              chamberRound.By() == 3 && chamberRound.Remaining == 0 &&
              (await A.Drain(A.Tcp, 100)).Count == 0,
              "chamber-round updates preserve the round class and chamber index without owner echo");
        await B.SendTcp(chamberRoundPacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof chamber-round updates");
        await A.SendTcp(new W(ClientPackets.chamberRound).I(trackedId).Sh(12).By(3).By(1).Framed());
        Check((await B.Drain(B.Tcp, 100)).Count == 0,
              "malformed chamber-round updates are rejected");

        var attachableFirePacket = new W(ClientPackets.attachableFirearmFire).I(trackedId)
            .Sh(1).Sh(2).B(true).By(1).V(1, 2, 3).V(4, 5, 6).Framed();
        await A.SendTcp(attachableFirePacket);
        var attachableFire = await B.ExpectTcp(ServerPackets.attachableFirearmFire);
        Check(attachableFire.I() == trackedId && attachableFire.Sh() == 1 &&
              attachableFire.Sh() == 2 && attachableFire.B() && attachableFire.By() == 1 &&
              attachableFire.F() == 1 && attachableFire.F() == 2 &&
              attachableFire.F() == 3 && attachableFire.F() == 4 &&
              attachableFire.F() == 5 && attachableFire.F() == 6 &&
              attachableFire.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
              "attachable-firearm shots preserve round, interface, and projectile data without owner echo");
        await B.SendTcp(attachableFirePacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof attachable-firearm shots");
        await A.SendTcp(new W(ClientPackets.attachableFirearmFire).I(trackedId)
            .Sh(1).Sh(2).B(true).By(1).V(float.NaN, 2, 3).V(4, 5, 6).Framed());
        Check((await B.Drain(B.Tcp, 100)).Count == 0,
              "attachable-firearm shots with non-finite vectors are rejected");
        await A.SendTcp(new W(ClientPackets.attachableFirearmFire).I(trackedId)
            .Sh(1).Sh(2).B(true).By(0).By(1).Framed());
        Check((await B.Drain(B.Tcp, 100)).Count == 0,
              "malformed attachable-firearm shots are rejected");

        var sosigWeaponFirePacket = new W(ClientPackets.sosigWeaponFire).I(trackedId)
            .F(1.5f).By(1).V(1, 2, 3).V(4, 5, 6).Framed();
        await A.SendTcp(sosigWeaponFirePacket);
        var sosigWeaponFire = await B.ExpectTcp(ServerPackets.sosigWeaponFire);
        Check(sosigWeaponFire.I() == trackedId && sosigWeaponFire.F() == 1.5f &&
              sosigWeaponFire.By() == 1 && sosigWeaponFire.F() == 1 &&
              sosigWeaponFire.F() == 2 && sosigWeaponFire.F() == 3 &&
              sosigWeaponFire.F() == 4 && sosigWeaponFire.F() == 5 &&
              sosigWeaponFire.F() == 6 && sosigWeaponFire.Remaining == 0 &&
              (await A.Drain(A.Tcp, 100)).Count == 0,
              "Sosig weapon fire preserves recoil and projectile data without owner echo");
        await B.SendTcp(sosigWeaponFirePacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof Sosig weapon fire");
        await A.SendTcp(new W(ClientPackets.sosigWeaponFire).I(trackedId)
            .F(float.NaN).By(1).V(1, 2, 3).V(4, 5, 6).Framed());
        Check((await B.Drain(B.Tcp, 100)).Count == 0,
              "Sosig weapon fire with non-finite recoil is rejected");
        await A.SendTcp(new W(ClientPackets.sosigWeaponFire).I(trackedId)
            .F(1.5f).By(1).V(1, 2, 3).Framed());
        Check((await B.Drain(B.Tcp, 100)).Count == 0,
              "malformed Sosig weapon fire is rejected");

        var lapdFirePacket = new W(ClientPackets.LAPD2019Fire).I(trackedId)
            .I(7).Sh(3).Sh(4).By(1).V(1, 2, 3).V(4, 5, 6).Framed();
        await A.SendTcp(lapdFirePacket);
        var lapdFire = await B.ExpectTcp(ServerPackets.LAPD2019Fire);
        Check(lapdFire.I() == trackedId && lapdFire.I() == 7 &&
              lapdFire.Sh() == 3 && lapdFire.Sh() == 4 && lapdFire.By() == 1 &&
              lapdFire.F() == 1 && lapdFire.F() == 2 && lapdFire.F() == 3 &&
              lapdFire.F() == 4 && lapdFire.F() == 5 && lapdFire.F() == 6 &&
              lapdFire.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
              "LAPD 2019 fire preserves chamber, round, and projectile data without owner echo");
        await B.SendTcp(lapdFirePacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof LAPD 2019 fire");
        await A.SendTcp(new W(ClientPackets.LAPD2019Fire).I(trackedId)
            .I(7).Sh(3).Sh(4).By(1).V(float.PositiveInfinity, 2, 3).V(4, 5, 6).Framed());
        Check((await B.Drain(B.Tcp, 100)).Count == 0,
              "LAPD 2019 fire with non-finite vectors is rejected");

        var gatlingFirePacket = new W(ClientPackets.gatlingGunFire).I(trackedId)
            .V(1, 2, 3).Q(0, 0, 0, 1).V(4, 5, 6).Framed();
        await A.SendTcp(gatlingFirePacket);
        var gatlingFire = await B.ExpectTcp(ServerPackets.gatlingGunFire);
        Check(gatlingFire.I() == trackedId && gatlingFire.F() == 1 &&
              gatlingFire.F() == 2 && gatlingFire.F() == 3 &&
              gatlingFire.F() == 0 && gatlingFire.F() == 0 &&
              gatlingFire.F() == 0 && gatlingFire.F() == 1 &&
              gatlingFire.F() == 4 && gatlingFire.F() == 5 &&
              gatlingFire.F() == 6 && gatlingFire.Remaining == 0 &&
              (await A.Drain(A.Tcp, 100)).Count == 0,
              "Gatling gun fire preserves projectile transforms without owner echo");
        await B.SendTcp(gatlingFirePacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof Gatling gun fire");
        await A.SendTcp(new W(ClientPackets.gatlingGunFire).I(trackedId)
            .V(1, 2, 3).Q(0, float.NaN, 0, 1).V(4, 5, 6).Framed());
        Check((await B.Drain(B.Tcp, 100)).Count == 0,
              "Gatling gun fire with non-finite rotation data is rejected");
        await A.SendTcp(new W(ClientPackets.gatlingGunFire).I(trackedId)
            .V(1, 2, 3).Q(0, 0, 0, 1).V(4, 5, 6).By(1).Framed());
        Check((await B.Drain(B.Tcp, 100)).Count == 0,
              "malformed Gatling gun fire is rejected");

        var flintlockFirePacket = new W(ClientPackets.flintlockWeaponFire).I(trackedId)
            .By(1).By(2).F(0.25f).I(4).B(true).F(2.5f)
            .By(1).V(1, 2, 3).V(4, 5, 6).Framed();
        await A.SendTcp(flintlockFirePacket);
        var flintlockFire = await B.ExpectTcp(ServerPackets.flintlockWeaponFire);
        Check(flintlockFire.I() == trackedId && flintlockFire.By() == 1 &&
              flintlockFire.By() == 2 && flintlockFire.F() == 0.25f &&
              flintlockFire.I() == 4 && flintlockFire.B() &&
              flintlockFire.F() == 2.5f && flintlockFire.By() == 1 &&
              flintlockFire.F() == 1 && flintlockFire.F() == 2 &&
              flintlockFire.F() == 3 && flintlockFire.F() == 4 &&
              flintlockFire.F() == 5 && flintlockFire.F() == 6 &&
              flintlockFire.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
              "flintlock fire preserves loading and projectile data without owner echo");
        await B.SendTcp(flintlockFirePacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof flintlock fire");
        await A.SendTcp(new W(ClientPackets.flintlockWeaponFire).I(trackedId)
            .By(1).By(2).F(float.NaN).I(4).B(true).F(2.5f)
            .By(1).V(1, 2, 3).V(4, 5, 6).Framed());
        Check((await B.Drain(B.Tcp, 100)).Count == 0,
              "flintlock fire with non-finite loading data is rejected");
        await A.SendTcp(new W(ClientPackets.flintlockWeaponFire).I(trackedId)
            .By(1).By(2).F(0.25f).I(4).B(true).F(2.5f).By(1).V(1, 2, 3).Framed());
        Check((await B.Drain(B.Tcp, 100)).Count == 0,
              "malformed flintlock fire is rejected");

        var nodeFirePacket = new W(ClientPackets.nodeFire).I(trackedId)
            .F(1.5f).V(1, 2, 3).Framed();
        await A.SendTcp(nodeFirePacket);
        var nodeFire = await B.ExpectTcp(ServerPackets.nodeFire);
        Check(nodeFire.I() == trackedId && nodeFire.F() == 1.5f &&
              nodeFire.F() == 1 && nodeFire.F() == 2 && nodeFire.F() == 3 &&
              nodeFire.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
              "tracked node fire preserves velocity and direction without owner echo");
        await B.SendTcp(nodeFirePacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof tracked node fire");
        await B.SendTcp(new W(ClientPackets.nodeFire).I(trackedId)
            .F(float.PositiveInfinity).V(1, 2, 3).Framed());
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "tracked node fire with non-finite velocity is rejected");

        var flintlockBurnOffPacket = new W(ClientPackets.flintlockWeaponBurnOffOuter).I(trackedId)
            .By(1).By(2).F(0.25f).I(7).B(true).F(2.5f)
            .By(1).V(1, 2, 3).V(4, 5, 6).Framed();
        await A.SendTcp(flintlockBurnOffPacket);
        var flintlockBurnOff = await B.ExpectTcp(ServerPackets.flintlockWeaponBurnOffOuter);
        Check(flintlockBurnOff.I() == trackedId && flintlockBurnOff.By() == 1 &&
              flintlockBurnOff.By() == 2 && flintlockBurnOff.F() == 0.25f &&
              flintlockBurnOff.I() == 7 && flintlockBurnOff.B() &&
              flintlockBurnOff.F() == 2.5f && flintlockBurnOff.By() == 1 &&
              flintlockBurnOff.F() == 1 && flintlockBurnOff.F() == 2 &&
              flintlockBurnOff.F() == 3 && flintlockBurnOff.F() == 4 &&
              flintlockBurnOff.F() == 5 && flintlockBurnOff.F() == 6 &&
              flintlockBurnOff.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
              "flintlock burn-off preserves loading and projectile data without owner echo");
        await B.SendTcp(flintlockBurnOffPacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof flintlock burn-off");
        await B.SendTcp(new W(ClientPackets.flintlockWeaponBurnOffOuter).I(trackedId)
            .By(1).By(2).F(float.NaN).I(7).B(true).F(2.5f)
            .By(1).V(1, 2, 3).V(4, 5, 6).Framed());
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "flintlock burn-off with non-finite loading data is rejected");

        foreach (var (clientPacket, serverPacket, name) in new[]
        {
            (ClientPackets.magazineAddRound, ServerPackets.magazineAddRound, "magazine"),
            (ClientPackets.clipAddRound, ServerPackets.clipAddRound, "clip"),
        })
        {
            var addRoundPacket = new W(clientPacket).I(trackedId).Sh(9).Framed();
            await A.SendTcp(addRoundPacket);
            var addRound = await B.ExpectTcp(serverPacket);
            Check(addRound.I() == trackedId && addRound.Sh() == 9 &&
                  addRound.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
                  $"{name} round additions preserve round class without owner echo");
            await B.SendTcp(addRoundPacket);
            Check((await A.Drain(A.Tcp, 100)).Count == 0,
                  $"a non-controller cannot spoof {name} round additions");
            await B.SendTcp(new W(clientPacket).I(trackedId).Sh(9).By(1).Framed());
            Check((await A.Drain(A.Tcp, 100)).Count == 0,
                  $"malformed {name} round additions are rejected");
        }

        var speedloaderPacket = new W(ClientPackets.speedloaderChamberLoad)
            .I(trackedId).Sh(9).By(4).Framed();
        await A.SendTcp(speedloaderPacket);
        var speedloader = await B.ExpectTcp(ServerPackets.speedloaderChamberLoad);
        Check(speedloader.I() == trackedId && speedloader.Sh() == 9 &&
              speedloader.By() == 4 && speedloader.Remaining == 0 &&
              (await A.Drain(A.Tcp, 100)).Count == 0,
              "speedloader chamber loads preserve round and chamber without owner echo");
        await B.SendTcp(speedloaderPacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof speedloader chamber loads");
        await B.SendTcp(new W(ClientPackets.speedloaderChamberLoad)
            .I(trackedId).Sh(9).By(4).By(1).Framed());
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "malformed speedloader chamber loads are rejected");

        var latchStatePacket = new W(ClientPackets.carlGustafLatchSate)
            .I(trackedId).By(2).By(3).Framed();
        await A.SendTcp(latchStatePacket);
        var latchState = await B.ExpectTcp(ServerPackets.carlGustafLatchSate);
        Check(latchState.I() == trackedId && latchState.By() == 2 &&
              latchState.By() == 3 && latchState.Remaining == 0 &&
              (await A.Drain(A.Tcp, 100)).Count == 0,
              "Carl Gustaf latch updates preserve type and state without owner echo");
        await B.SendTcp(latchStatePacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof Carl Gustaf latch updates");
        await B.SendTcp(new W(ClientPackets.carlGustafLatchSate)
            .I(trackedId).By(2).By(3).By(1).Framed());
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "malformed Carl Gustaf latch updates are rejected");

        var shellSlidePacket = new W(ClientPackets.carlGustafShellSlideSate)
            .I(trackedId).By(4).Framed();
        await A.SendTcp(shellSlidePacket);
        var shellSlide = await B.ExpectTcp(ServerPackets.carlGustafShellSlideSate);
        Check(shellSlide.I() == trackedId && shellSlide.By() == 4 &&
              shellSlide.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
              "Carl Gustaf shell-slide updates preserve state without owner echo");
        await B.SendTcp(shellSlidePacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof Carl Gustaf shell-slide updates");
        await B.SendTcp(new W(ClientPackets.carlGustafShellSlideSate)
            .I(trackedId).By(4).By(1).Framed());
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "malformed Carl Gustaf shell-slide updates are rejected");

        var sightFlipperPacket = new W(ClientPackets.sightFlipperState)
            .I(trackedId).I(1).B(true).Framed();
        await A.SendTcp(sightFlipperPacket);
        var sightFlipper = await B.ExpectTcp(ServerPackets.sightFlipperState);
        Check(sightFlipper.I() == trackedId && sightFlipper.I() == 1 &&
              sightFlipper.B() && sightFlipper.Remaining == 0 &&
              (await A.Drain(A.Tcp, 100)).Count == 0,
              "sight-flipper updates preserve index and aperture without owner echo");
        await B.SendTcp(sightFlipperPacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof sight-flipper updates");
        await B.SendTcp(new W(ClientPackets.sightFlipperState)
            .I(trackedId).I(1).B(true).By(1).Framed());
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "malformed sight-flipper updates are rejected");
        await B.SendTcp(new W(ClientPackets.sightFlipperState)
            .I(trackedId).I(-1).B(true).Framed());
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "negative sight-flipper indices are rejected");

        var sightRaiserPacket = new W(ClientPackets.sightRaiserState)
            .I(trackedId).I(2).By(3).Framed();
        await A.SendTcp(sightRaiserPacket);
        var sightRaiser = await B.ExpectTcp(ServerPackets.sightRaiserState);
        Check(sightRaiser.I() == trackedId && sightRaiser.I() == 2 &&
              sightRaiser.By() == 3 && sightRaiser.Remaining == 0 &&
              (await A.Drain(A.Tcp, 100)).Count == 0,
              "sight-raiser updates preserve index and height without owner echo");
        await B.SendTcp(sightRaiserPacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof sight-raiser updates");
        await B.SendTcp(new W(ClientPackets.sightRaiserState)
            .I(trackedId).I(2).By(3).By(1).Framed());
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "malformed sight-raiser updates are rejected");
        await B.SendTcp(new W(ClientPackets.sightRaiserState)
            .I(trackedId).I(-1).By(3).Framed());
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "negative sight-raiser indices are rejected");

        var roundSplodePacket = new W(ClientPackets.roundSplode)
            .I(trackedId).F(1.5f).B(true).Framed();
        await A.SendTcp(roundSplodePacket);
        var roundSplode = await B.ExpectTcp(ServerPackets.roundSplode);
        Check(roundSplode.I() == trackedId && roundSplode.F() == 1.5f &&
              roundSplode.B() && roundSplode.Remaining == 0 &&
              (await A.Drain(A.Tcp, 100)).Count == 0,
              "round explosion preserves impulse data without owner echo");
        await B.SendTcp(roundSplodePacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof round explosions");
        await B.SendTcp(new W(ClientPackets.roundSplode)
            .I(trackedId).F(float.PositiveInfinity).B(true).Framed());
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "round explosions with non-finite impulse are rejected");
        await B.SendTcp(new W(ClientPackets.roundSplode)
            .I(trackedId).F(1.5f).B(true).By(1).Framed());
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "malformed round explosions are rejected");

        var extractBatteryPacket = new W(ClientPackets.LAPD2019ExtractBattery)
            .I(trackedId).Framed();
        await A.SendTcp(extractBatteryPacket);
        var extractBattery = await B.ExpectTcp(ServerPackets.LAPD2019ExtractBattery);
        Check(extractBattery.I() == trackedId && extractBattery.Remaining == 0 &&
              (await A.Drain(A.Tcp, 100)).Count == 0,
              "LAPD 2019 battery extraction relays without owner echo");
        await B.SendTcp(extractBatteryPacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof LAPD 2019 battery extraction");
        await B.SendTcp(new W(ClientPackets.LAPD2019ExtractBattery)
            .I(trackedId).By(1).Framed());
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "malformed LAPD 2019 battery extraction is rejected");

        var loadBatteryPacket = new W(ClientPackets.LAPD2019LoadBattery)
            .I(trackedId).I(batteryTrackedId).Framed();
        await OnLoop(server, () =>
        {
            server.Objects.Update(
                batteryTrackedId, B.Id, "Arena", 7, (int)ServerPackets.trackedObject, Array.Empty<byte>());
            return true;
        });
        await A.SendTcp(loadBatteryPacket);
        Check((await B.Drain(B.Tcp, 100)).Count == 0,
              "a client cannot load a battery controlled by another player");
        await OnLoop(server, () =>
        {
            server.Objects.Update(
                batteryTrackedId, A.Id, "Arena", 7, (int)ServerPackets.trackedObject, Array.Empty<byte>());
            return true;
        });
        await OnLoop(server, () =>
        {
            server.Objects.Update(
                batteryTrackedId, A.Id, "OtherScene", 7, (int)ServerPackets.trackedObject, Array.Empty<byte>());
            return true;
        });
        await A.SendTcp(loadBatteryPacket);
        Check((await B.Drain(B.Tcp, 100)).Count == 0,
              "LAPD 2019 battery loading rejects a battery from another room");
        await OnLoop(server, () =>
        {
            server.Objects.Update(
                batteryTrackedId, A.Id, "Arena", 7, (int)ServerPackets.trackedObject, Array.Empty<byte>());
            return true;
        });
        await A.SendTcp(new W(ClientPackets.LAPD2019LoadBattery)
            .I(trackedId).I(-1).Framed());
        Check((await B.Drain(B.Tcp, 100)).Count == 0,
              "LAPD 2019 battery loading rejects an untracked battery");
        await A.SendTcp(loadBatteryPacket);
        var loadBattery = await B.ExpectTcp(ServerPackets.LAPD2019LoadBattery);
        Check(loadBattery.I() == trackedId && loadBattery.I() == batteryTrackedId &&
              loadBattery.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
              "LAPD 2019 battery loading validates both owners and relays without echo");
        await B.SendTcp(new W(ClientPackets.LAPD2019LoadBattery)
            .I(trackedId).I(batteryTrackedId).By(1).Framed());
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "malformed LAPD 2019 battery loads are rejected");
        await OnLoop(server, () =>
        {
            server.Objects.Remove(batteryTrackedId);
            return true;
        });

        var sosigVaporizePacket = new W(ClientPackets.sosigVaporize)
            .I(trackedId).By(3).Framed();
        await A.SendTcp(sosigVaporizePacket);
        var sosigVaporize = await B.ExpectTcp(ServerPackets.sosigVaporize);
        Check(sosigVaporize.I() == trackedId && sosigVaporize.By() == 3 &&
              sosigVaporize.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
              "Sosig vaporization preserves IFF without owner echo");
        await B.SendTcp(sosigVaporizePacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof Sosig vaporization");
        await B.SendTcp(new W(ClientPackets.sosigVaporize)
            .I(trackedId).By(3).By(1).Framed());
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "malformed Sosig vaporization is rejected");

        var autoMeaterStatePacket = new W(ClientPackets.autoMeaterSetState)
            .I(trackedId).By(2).Framed();
        await A.SendTcp(autoMeaterStatePacket);
        var autoMeaterState = await B.ExpectTcp(ServerPackets.autoMeaterSetState);
        Check(autoMeaterState.I() == trackedId && autoMeaterState.By() == 2 &&
              autoMeaterState.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
              "AutoMeater state changes relay without owner echo");
        await B.SendTcp(autoMeaterStatePacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof AutoMeater state changes");
        await B.SendTcp(new W(ClientPackets.autoMeaterSetState)
            .I(trackedId).By(2).By(1).Framed());
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "malformed AutoMeater state changes are rejected");

        var autoMeaterBladesPacket = new W(ClientPackets.autoMeaterSetBladesActive)
            .I(trackedId).B(true).Framed();
        await A.SendTcp(autoMeaterBladesPacket);
        var autoMeaterBlades = await B.ExpectTcp(ServerPackets.autoMeaterSetBladesActive);
        Check(autoMeaterBlades.I() == trackedId && autoMeaterBlades.B() &&
              autoMeaterBlades.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
              "AutoMeater blade activation relays without owner echo");
        await B.SendTcp(autoMeaterBladesPacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof AutoMeater blade activation");

        foreach (var (clientPacket, serverPacket, label) in new[]
        {
            (ClientPackets.sosigSetIFF, ServerPackets.sosigSetIFF, "current IFF"),
            (ClientPackets.sosigSetOriginalIFF, ServerPackets.sosigSetOriginalIFF, "original IFF"),
        })
        {
            var setIFFPacket = new W(clientPacket).I(trackedId).By(4).Framed();
            await A.SendTcp(setIFFPacket);
            var setIFF = await B.ExpectTcp(serverPacket);
            Check(setIFF.I() == trackedId && setIFF.By() == 4 &&
                  setIFF.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
                  $"Sosig {label} changes relay without owner echo");
            await B.SendTcp(setIFFPacket);
            Check((await A.Drain(A.Tcp, 100)).Count == 0,
                  $"a non-controller cannot spoof Sosig {label} changes");
        }

        foreach (var (clientPacket, serverPacket, label) in new[]
        {
            (ClientPackets.sosigSetBodyState, ServerPackets.sosigSetBodyState, "body-state"),
            (ClientPackets.sosigSpeakState, ServerPackets.sosigSpeakState, "speech-state"),
        })
        {
            var statePacket = new W(clientPacket).I(trackedId).By(2).Framed();
            await A.SendTcp(statePacket);
            var state = await B.ExpectTcp(serverPacket);
            Check(state.I() == trackedId && state.By() == 2 &&
                  state.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
                  $"Sosig {label} changes relay without owner echo");
            await B.SendTcp(statePacket);
            Check((await A.Drain(A.Tcp, 100)).Count == 0,
                  $"a non-controller cannot spoof Sosig {label} changes");
        }

        var integratedFirePacket = new W(ClientPackets.integratedFirearmFire).I(trackedId)
            .Sh(11).Sh(12).By(1).V(1, 2, 3).V(4, 5, 6).Framed();
        await A.SendTcp(integratedFirePacket);
        var integratedFire = await B.ExpectTcp(ServerPackets.integratedFirearmFire);
        Check(integratedFire.I() == trackedId && integratedFire.Sh() == 11 &&
              integratedFire.Sh() == 12 && integratedFire.By() == 1 &&
              integratedFire.F() == 1 && integratedFire.F() == 2 && integratedFire.F() == 3 &&
              integratedFire.F() == 4 && integratedFire.F() == 5 && integratedFire.F() == 6 &&
              integratedFire.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
              "integrated-firearm shots are relayed to the room without echoing to their owner");
        await B.SendTcp(integratedFirePacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof integrated-firearm shots");

        var breakActionPacket = new W(ClientPackets.breakActionWeaponFire).I(trackedId)
            .Sh(13).Sh(14).By(1).By(1).V(1, 2, 3).V(4, 5, 6).Framed();
        await A.SendTcp(breakActionPacket);
        var breakAction = await B.ExpectTcp(ServerPackets.breakActionWeaponFire);
        Check(breakAction.I() == trackedId && breakAction.Sh() == 13 && breakAction.Sh() == 14 &&
              breakAction.By() == 1 && breakAction.By() == 1 &&
              breakAction.F() == 1 && breakAction.F() == 2 && breakAction.F() == 3 &&
              breakAction.F() == 4 && breakAction.F() == 5 && breakAction.F() == 6 &&
              breakAction.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
              "break-action shots are relayed to the room without echoing to their owner");
        await B.SendTcp(breakActionPacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof break-action shots");

        var derringerPacket = new W(ClientPackets.derringerFire).I(trackedId)
            .Sh(15).Sh(16).By(1).By(1).V(1, 2, 3).V(4, 5, 6).Framed();
        await A.SendTcp(derringerPacket);
        var derringer = await B.ExpectTcp(ServerPackets.derringerFire);
        Check(derringer.I() == trackedId && derringer.Sh() == 15 && derringer.Sh() == 16 &&
              derringer.By() == 1 && derringer.By() == 1 &&
              derringer.F() == 1 && derringer.F() == 2 && derringer.F() == 3 &&
              derringer.F() == 4 && derringer.F() == 5 && derringer.F() == 6 &&
              derringer.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
              "derringer shots are relayed to the room without echoing to their owner");
        await B.SendTcp(derringerPacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof derringer shots");

        var revolverPacket = new W(ClientPackets.revolverFire).I(trackedId)
            .Sh(17).Sh(18).By(2).By(1).V(1, 2, 3).V(4, 5, 6).Framed();
        await A.SendTcp(revolverPacket);
        var revolver = await B.ExpectTcp(ServerPackets.revolverFire);
        Check(revolver.I() == trackedId && revolver.Sh() == 17 && revolver.Sh() == 18 &&
              revolver.By() == 2 && revolver.By() == 1 &&
              revolver.F() == 1 && revolver.F() == 2 && revolver.F() == 3 &&
              revolver.F() == 4 && revolver.F() == 5 && revolver.F() == 6 &&
              revolver.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
              "revolver shots are relayed to the room without echoing to their owner");
        await B.SendTcp(revolverPacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof revolver shots");

        var revolvingShotgunPacket = new W(ClientPackets.revolvingShotgunFire).I(trackedId)
            .Sh(19).Sh(20).By(3).By(1).V(1, 2, 3).V(4, 5, 6).Framed();
        await A.SendTcp(revolvingShotgunPacket);
        var revolvingShotgun = await B.ExpectTcp(ServerPackets.revolvingShotgunFire);
        Check(revolvingShotgun.I() == trackedId && revolvingShotgun.Sh() == 19 &&
              revolvingShotgun.Sh() == 20 && revolvingShotgun.By() == 3 &&
              revolvingShotgun.By() == 1 && revolvingShotgun.F() == 1 &&
              revolvingShotgun.F() == 2 && revolvingShotgun.F() == 3 &&
              revolvingShotgun.F() == 4 && revolvingShotgun.F() == 5 &&
              revolvingShotgun.F() == 6 && revolvingShotgun.Remaining == 0 &&
              (await A.Drain(A.Tcp, 100)).Count == 0,
              "revolving-shotgun shots are relayed to the room without echoing to their owner");
        await B.SendTcp(revolvingShotgunPacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof revolving-shotgun shots");

        var singleActionPacket = new W(ClientPackets.singleActionRevolverFire).I(trackedId)
            .Sh(21).Sh(22).By(4).By(1).V(1, 2, 3).V(4, 5, 6).Framed();
        await A.SendTcp(singleActionPacket);
        var singleAction = await B.ExpectTcp(ServerPackets.singleActionRevolverFire);
        Check(singleAction.I() == trackedId && singleAction.Sh() == 21 &&
              singleAction.Sh() == 22 && singleAction.By() == 4 && singleAction.By() == 1 &&
              singleAction.F() == 1 && singleAction.F() == 2 && singleAction.F() == 3 &&
              singleAction.F() == 4 && singleAction.F() == 5 && singleAction.F() == 6 &&
              singleAction.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
              "single-action revolver shots are relayed without echoing to their owner");
        await B.SendTcp(singleActionPacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof single-action revolver shots");

        var leverActionPacket = new W(ClientPackets.leverActionFirearmFire).I(trackedId)
            .Sh(23).Sh(24).B(true).By(1).V(1, 2, 3).V(4, 5, 6).Framed();
        await A.SendTcp(leverActionPacket);
        var leverAction = await B.ExpectTcp(ServerPackets.leverActionFirearmFire);
        Check(leverAction.I() == trackedId && leverAction.Sh() == 23 &&
              leverAction.Sh() == 24 && leverAction.B() && leverAction.By() == 1 &&
              leverAction.F() == 1 && leverAction.F() == 2 && leverAction.F() == 3 &&
              leverAction.F() == 4 && leverAction.F() == 5 && leverAction.F() == 6 &&
              leverAction.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
              "lever-action shots are relayed without echoing to their owner");
        await B.SendTcp(leverActionPacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof lever-action shots");

        var grapplePacket = new W(ClientPackets.grappleGunFire).I(trackedId)
            .Sh(25).Sh(26).By(1).By(1).V(1, 2, 3).V(4, 5, 6).Framed();
        await A.SendTcp(grapplePacket);
        var grapple = await B.ExpectTcp(ServerPackets.grappleGunFire);
        Check(grapple.I() == trackedId && grapple.Sh() == 25 && grapple.Sh() == 26 &&
              grapple.By() == 1 && grapple.By() == 1 &&
              grapple.F() == 1 && grapple.F() == 2 && grapple.F() == 3 &&
              grapple.F() == 4 && grapple.F() == 5 && grapple.F() == 6 &&
              grapple.Remaining == 0 && (await A.Drain(A.Tcp, 100)).Count == 0,
              "grapple-gun shots are relayed without echoing to their owner");
        await B.SendTcp(grapplePacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof grapple-gun shots");

        var stingerPacket = new W(ClientPackets.stingerLauncherFire).I(trackedId)
            .V(7, 8, 9).V(1, 2, 3).Q(0, 0, 0, 1).Framed();
        await A.SendTcp(stingerPacket);
        var stinger = await B.ExpectTcp(ServerPackets.stingerLauncherFire);
        Check(stinger.I() == trackedId && stinger.F() == 7 && stinger.F() == 8 &&
              stinger.F() == 9 && stinger.F() == 1 && stinger.F() == 2 &&
              stinger.F() == 3 && stinger.F() == 0 && stinger.F() == 0 &&
              stinger.F() == 0 && stinger.F() == 1 && stinger.Remaining == 0 &&
              (await A.Drain(A.Tcp, 100)).Count == 0,
              "stinger launches preserve target, muzzle, and rotation data without sender echo");
        await B.SendTcp(stingerPacket);
        Check((await A.Drain(A.Tcp, 100)).Count == 0,
              "a non-controller cannot spoof stinger launches");

        A.SendUdpBatched(new W(ClientPackets.trackedObjects).Raw(new byte[] { 1 }).I(trackedId)
            .Raw(new byte[] { 0xAA }).Framed());
        var trackedUpdate = await TestClient.Next(B.Udp, 500);
        var udpRelayCount = await OnLoop(server, () =>
            server.PassthroughCounts.GetValueOrDefault((int)ClientPackets.trackedObjects));
        Check(trackedUpdate is { id: (int)ServerPackets.trackedObjects } &&
              trackedUpdate.Value.body[0] == 1 &&
              BinaryPrimitives.ReadInt32LittleEndian(trackedUpdate.Value.body.AsSpan(1)) == trackedId &&
              trackedUpdate.Value.body[^1] == 0xAA && udpRelayCount == 1,
              $"tracked-object state updates retain H3MP's UDP transport (relay count {udpRelayCount})");

        await B.SendTcp(new W(ClientPackets.breakableGlassDamage).I(trackedId)
            .Raw(new byte[] { 0x10, 0x20 }).Framed());
        var glassDamage = await TestClient.Next(A.Tcp, 500);
        Check(glassDamage is { id: (int)ServerPackets.breakableGlassDamage } &&
              BinaryPrimitives.ReadInt32LittleEndian(glassDamage.Value.body) == trackedId &&
              glassDamage.Value.body[^2..].SequenceEqual(new byte[] { 0x10, 0x20 }) &&
              (await B.Drain(B.Tcp, 100)).Count == 0,
              "breakable-glass damage is routed only to the tracked object's controller");

        await A.SendTcp(new W(ClientPackets.playerDamage).I(B.Id).F(0.75f).B(true)
            .Raw(new byte[] { 0x33 }).Framed());
        var playerDamage = await B.ExpectTcp(ServerPackets.playerDamage);
        Check(playerDamage.F() == 0.75f && playerDamage.B() && playerDamage.Bytes[^1] == 0x33 &&
              (await A.Drain(A.Tcp, 100)).Count == 0,
              "player damage is routed to its target with the target ID removed");

        var passthroughCounts = await OnLoop(server, () => server.PassthroughCounts.ToDictionary(k => k.Key, v => v.Value));
        var trackedRoomCounts = await OnLoop(server, () => server.TrackedRoomRoutedCounts.ToDictionary(k => k.Key, v => v.Value));
        Check(!passthroughCounts.ContainsKey((int)ClientPackets.weaponFire) &&
              !passthroughCounts.ContainsKey((int)ClientPackets.remoteGunChamber) &&
              !passthroughCounts.ContainsKey((int)ClientPackets.integratedFirearmFire) &&
              !passthroughCounts.ContainsKey((int)ClientPackets.breakActionWeaponFire) &&
              !passthroughCounts.ContainsKey((int)ClientPackets.derringerFire) &&
              !passthroughCounts.ContainsKey((int)ClientPackets.revolverFire) &&
              !passthroughCounts.ContainsKey((int)ClientPackets.revolvingShotgunFire) &&
              !passthroughCounts.ContainsKey((int)ClientPackets.singleActionRevolverFire) &&
              !passthroughCounts.ContainsKey((int)ClientPackets.leverActionFirearmFire) &&
              !passthroughCounts.ContainsKey((int)ClientPackets.grappleGunFire) &&
              !passthroughCounts.ContainsKey((int)ClientPackets.stingerLauncherFire) &&
              passthroughCounts.GetValueOrDefault((int)ClientPackets.sosigPickupItem) == 1 &&
              passthroughCounts.GetValueOrDefault((int)ClientPackets.trackedObjects) == 1 &&
              trackedRoomCounts.GetValueOrDefault((int)ClientPackets.weaponFire) == 1 &&
              trackedRoomCounts.GetValueOrDefault((int)ClientPackets.remoteGunChamber) == 1 &&
              trackedRoomCounts.GetValueOrDefault((int)ClientPackets.integratedFirearmFire) == 1 &&
              trackedRoomCounts.GetValueOrDefault((int)ClientPackets.breakActionWeaponFire) == 1 &&
              trackedRoomCounts.GetValueOrDefault((int)ClientPackets.derringerFire) == 1 &&
              trackedRoomCounts.GetValueOrDefault((int)ClientPackets.revolverFire) == 1 &&
              trackedRoomCounts.GetValueOrDefault((int)ClientPackets.revolvingShotgunFire) == 1 &&
              trackedRoomCounts.GetValueOrDefault((int)ClientPackets.singleActionRevolverFire) == 1 &&
              trackedRoomCounts.GetValueOrDefault((int)ClientPackets.leverActionFirearmFire) == 1 &&
              trackedRoomCounts.GetValueOrDefault((int)ClientPackets.grappleGunFire) == 1 &&
              trackedRoomCounts.GetValueOrDefault((int)ClientPackets.stingerLauncherFire) == 1,
              "explicit tracked-weapon routes are ownership-validated and not counted as experimental passthrough");

        var laserState = new byte[LaserState.Offset + LaserState.Size];
        LaserState.Write(laserState, 2, 1, 4);
        var laserUpdate = new W(ClientPackets.trackedObjects).Raw(new byte[] { 2 }).I(trackedId)
            .B(true).V(1, 2, 3).Q(0, 0, 0, 1).I(laserState.Length).Raw(laserState).B(false);
        A.SendUdpBatched(laserUpdate.Framed());
        var laserUdp = await TestClient.Next(B.Udp, 500);
        Check(laserUdp is { id: (int)ServerPackets.trackedObjects } &&
              laserUdp.Value.body.SequenceEqual(laserUpdate.Payload()[4..]),
              "laser attachment state survives a real tracked-item UDP relay");

        var laserFinal = new W(ClientPackets.objectUpdate).Raw(new byte[] { 3 }).I(trackedId)
            .B(true).V(1, 2, 3).Q(0, 0, 0, 1).I(laserState.Length).Raw(laserState).B(false);
        await A.SendTcp(laserFinal.Framed());
        var laserTcp = await B.ExpectTcp(ServerPackets.objectUpdate);
        Check(laserTcp.Bytes.SequenceEqual(laserFinal.Payload()[4..]),
              "final laser attachment state survives H3MP's reliable TCP update");
    }

    Section("TCP framing robustness");
    {
        var ping = new W(ClientPackets.ping).L(42).Framed();
        await A.SendTcpRaw(ping[..3]); await Task.Delay(40);
        await A.SendTcpRaw(ping[3..9]); await Task.Delay(40);
        await A.SendTcpRaw(ping[9..]);
        Check((await A.ExpectTcp(ServerPackets.ping)).L() == 42, "packet split across 3 TCP writes is reassembled");

        await A.SendTcpRaw(new W(ClientPackets.ping).L(1).Framed().Concat(new W(ClientPackets.ping).L(2).Framed()).ToArray());
        Check((await A.ExpectTcp(ServerPackets.ping)).L() == 1 && (await A.ExpectTcp(ServerPackets.ping)).L() == 2,
              "two packets in one TCP write are both processed, in order");

        using var releaseLoop = new ManualResetEventSlim();
        var loopEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Check(server.Post(() => { loopEntered.TrySetResult(); releaseLoop.Wait(); }),
              "test can pause the game loop to exercise inbound backpressure");
        try
        {
            await loopEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            const int burstCount = 400;
            byte[] burst = Enumerable.Range(1, burstCount)
                .SelectMany(i => new W(ClientPackets.ping).L(i).Framed()).ToArray();
            await A.SendTcpRaw(burst);
            await Task.Delay(100);
        }
        finally { releaseLoop.Set(); }

        var pressureReplies = await A.Drain(A.Tcp, 3000);
        Check(pressureReplies.Count == 400 &&
              new R(pressureReplies[^1].body).L() == 400,
              "bounded game-loop queue backpressures TCP without losing packet order");
    }

    // ------------------------------------------------------------------------------------------
    Section("Hostile / unexpected input");
    {
        int udpDropLogsBefore;
        lock (logLines)
            udpDropLogsBefore = logLines.Count(line => line.Contains("Dropped UDP datagram reason=short_header"));
        using (var malformedUdp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
        {
            byte[] shortDatagram = [0x01];
            var serverEndpoint = new IPEndPoint(IPAddress.Loopback, port);
            for (int i = 0; i < 150; i++)
            {
                malformedUdp.Send(shortDatagram, shortDatagram.Length, serverEndpoint);
                await Task.Delay(5);
            }
        }
        await Task.Delay(100);
        int udpDropLogsAfter;
        lock (logLines)
            udpDropLogsAfter = logLines.Count(line => line.Contains("Dropped UDP datagram reason=short_header"));
        Check(udpDropLogsAfter - udpDropLogsBefore == 1,
              "malformed UDP drop logs are throttled during a burst");

        A.SendUdpBatched(State(float.NaN).Framed());
        byte[] badExtraLength = State(1).Framed();
        BinaryPrimitives.WriteInt16LittleEndian(badExtraLength.AsSpan(badExtraLength.Length - sizeof(short)), 1);
        A.SendUdpBatched(badExtraLength);
        await Task.Delay(100);
        Check((await B.Drain(B.Udp, 100)).Count == 0,
              "non-finite player state and inconsistent extra-data lengths are not relayed");

        await A.SendTcp(new W(ClientPackets.playerScene).I(9999).Raw(new byte[] { 1, 2, 3 }).Framed());
        await A.SendTcp(new W(ClientPackets.ping).L(7).Framed());
        Check((await A.ExpectTcp(ServerPackets.ping)).L() == 7, "malformed packet is dropped; connection and server survive");
        bool warned; lock (logLines) warned = logLines.Any(l => l.Contains("Malformed") && l.Contains("playerScene"));
        Check(warned, "malformed packet was logged");

        await B.SendTcp(new W(ClientPackets.destroyObject).I(99).B(true).Framed());
        await A.SendTcp(new W(ClientPackets.ping).L(8).Framed());
        Check((await B.Drain(B.Tcp, 150)).Count == 0 &&
              await OnLoop(server, () => server.Objects.Get(99)?.Controller) == A.Id,
              "client cannot destroy another player's object");
        await A.ExpectTcp(ServerPackets.ping);
        var unhandled = await OnLoop(server, () => server.UnhandledCounts.ToDictionary(k => k.Key, v => v.Value));
        Check(!unhandled.ContainsKey((int)ClientPackets.destroyObject),
              "registered object packet is no longer counted as unhandled");

        var G = await TestClient.ConnectAsync(port);
        await G.ExpectTcp(ServerPackets.welcome);
        await G.SendTcpRaw(BitConverter.GetBytes(int.MaxValue));
        Check(await G.WaitClosed(1500), "absurd packet length -> that client is disconnected");

        var H = await TestClient.ConnectAsync(port);
        await H.ExpectTcp(ServerPackets.welcome);
        await H.SendTcp(new W(ClientPackets.playerScene).S("Evil").Framed());
        Check((await B.Drain(B.Tcp, 300)).Count == 0, "packets before the welcome handshake are ignored, not relayed");
        Check(await H.WaitClosed(3500), "client that never completes the handshake is dropped (timeout)");
        await A.SendTcp(new W(ClientPackets.ping).L(9).Framed());
        Check((await A.ExpectTcp(ServerPackets.ping)).L() == 9, "other clients unaffected by all of the above");
        G.Dispose(); H.Dispose();
    }

    // ------------------------------------------------------------------------------------------
    Section("Explicit clientDisconnect");
    {
        var (E, eGot) = await Join(port, "eve", "Arena", 7);
        var initForLateJoin = await E.ExpectTcp(ServerPackets.initTNHInstances);
        Check(initForLateJoin.I() > 0, "late join receives current TNH state before tracked-object replay");
        var lateInstance = await E.ExpectTcp(ServerPackets.addInstance);
        Check(lateInstance.I() > 0, "late join receives standalone instance replay before tracked-object replay");
        Check(eGot.Any(packet => packet.id == ServerPackets.trackedObject),
              "joining client receives cached tracked objects during the handshake");
        var spawnA = await A.ExpectTcp(ServerPackets.spawnPlayer);
        var reqA = await A.ExpectTcp(ServerPackets.updateRequest);
        var spawnB = await B.ExpectTcp(ServerPackets.spawnPlayer);
        var reqB = await B.ExpectTcp(ServerPackets.updateRequest);
        Check(spawnA.I() == E.Id && spawnB.I() == E.Id,
              "existing players are told about the newcomer");
        Check(!reqA.B() && reqA.I() == E.Id && !reqB.B() && reqB.I() == E.Id,
              "joining a populated room requests up-to-date objects from existing players");
        await E.SendTcp(new W(ClientPackets.DoneLoadingScene).Framed());
        bool loadedBeforePeers = false;
        for (int attempt = 0; attempt < 100 && !loadedBeforePeers; attempt++)
        {
            lock (logLines)
                loadedBeforePeers = logLines.Any(line =>
                    line.Contains($"Client {E.Id} finished scene loading before peer object sync completed."));
            if (!loadedBeforePeers) await Task.Delay(10);
        }
        Check(loadedBeforePeers, "early scene-load completion keeps peer-sync state pending");
        await A.SendTcp(new W(ClientPackets.DoneSendingUpdaToDateObjects).I(E.Id).Framed());
        await B.SendTcp(new W(ClientPackets.DoneSendingUpdaToDateObjects).I(E.Id).Framed());
        Check((await E.ExpectTcp(ServerPackets.trackedObject)).I() >= 0,
              "cached objects are sent when peer sync completes after scene loading");
        await A.SendTcp(new W(ClientPackets.destroyObject).I(99).B(true).Framed());
        Check((await B.ExpectTcp(ServerPackets.destroyObject)).I() == 99 &&
              (await E.ExpectTcp(ServerPackets.destroyObject)).I() == 99 &&
              await OnLoop(server, () => server.Objects.Get(99)) == null,
              "object owner can destroy its registered object");
        await E.SendTcp(new W(ClientPackets.clientDisconnect).L(0).Framed());     // predates this connection
        await E.SendTcp(new W(ClientPackets.ping).L(5).Framed());
        Check((await E.ExpectTcp(ServerPackets.ping)).L() == 5, "stale clientDisconnect (older than the connection) is ignored");
        await E.SendTcp(new W(ClientPackets.clientDisconnect).L(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 1000).Framed());
        Check((await A.ExpectTcp(ServerPackets.clientDisconnect, 3000)).I() == E.Id, "real clientDisconnect removes the player and notifies others");
        Check(await E.WaitClosed(1500), "server closes that connection");
        E.Dispose();
    }

    Section("Object sync cleanup on disconnect and slot reuse");
    {
        var syncCfg = new ServerConfig { Port = 0, UdpEncryptionRequired = false, TcpEncryptionRequired = false, MaxClientCount = 2, MaxConnectionsPerIp = 0, MaxConnectsPerIpPerMinute = 0, BanFile = null };
        var sync = new GameServer(syncCfg, new Logger { Min = LogLevel.Error });
        sync.Start();
        var (syncA, _) = await Join(sync.Port, "sync-a", "Sync");
        var (syncB, _) = await Join(sync.Port, "sync-b", "Sync");
        await syncA.ExpectTcp(ServerPackets.spawnPlayer);
        var firstRequest = await syncA.ExpectTcp(ServerPackets.updateRequest);
        Check(!firstRequest.B() && firstRequest.I() == syncB.Id &&
              await OnLoop(sync, () => sync.PendingObjectSyncCount) == 1,
              "joining client creates one peer-sync waiter");

        syncB.Dispose();
        await syncA.ExpectTcp(ServerPackets.clientDisconnect);
        Check(await OnLoop(sync, () => sync.PendingObjectSyncCount) == 0,
              "disconnect removes the departed destination from peer-sync state");

        var (syncB2, _) = await Join(sync.Port, "sync-b2", "Sync");
        await syncA.ExpectTcp(ServerPackets.spawnPlayer);
        var reusedRequest = await syncA.ExpectTcp(ServerPackets.updateRequest);
        Check(syncB2.Id == syncB.Id && !reusedRequest.B() && reusedRequest.I() == syncB2.Id &&
              await OnLoop(sync, () => sync.PendingObjectSyncCount) == 1,
              "reused slot receives a fresh object-sync request");
        await syncA.SendTcp(new W(ClientPackets.DoneSendingUpdaToDateObjects).I(syncB2.Id).Framed());
        await syncB2.SendTcp(new W(ClientPackets.DoneLoadingScene).Framed());
        await Task.Delay(50);
        Check(await OnLoop(sync, () => sync.PendingObjectSyncCount) == 0,
              "fresh sync completion clears only the new slot's waiter");
        syncB2.Dispose();
        syncA.Dispose();
        await sync.StopAsync();
    }

    Section("Disconnect and slot reuse");
    {
        B.Dispose();
        var r = await A.ExpectTcp(ServerPackets.clientDisconnect, 3000);
        Check(r.I() == 2, "remaining player is told who left");
        var inRoom = await OnLoop(server, () => server.Rooms.In("Arena", 7).ToArray());
        Check(inRoom.SequenceEqual(new[] { 1 }), "leaver removed from the room index");
        var (D, dGot) = await Join(port, "dave", "Arena", 7);
        Check(D.Id == 2, "freed slot is reused");
        Check(dGot[0].id == ServerPackets.spawnPlayer && dGot[0].r.I() == 1, "new player sees the one who stayed");
        await A.ExpectTcp(ServerPackets.spawnPlayer);

        Section("Server full");
        var fullCfg = new ServerConfig { Port = 0, UdpEncryptionRequired = false, TcpEncryptionRequired = false, MaxClientCount = 1, MaxConnectionsPerIp = 0, MaxConnectsPerIpPerMinute = 0, BanFile = null };
        var full = new GameServer(fullCfg, new Logger { Min = LogLevel.Error });
        full.Start();
        var (X, _) = await Join(full.Port, "x", "S");
        var Y = await TestClient.ConnectAsync(full.Port);
        Check(await Y.WaitClosed(1500), "connection beyond MaxClientCount is refused");
        Check(Y.Tcp.Reader.Count == 0, "...without ever receiving a welcome");
        X.Dispose(); Y.Dispose();
        await full.StopAsync();

        Section("Metrics HTTP endpoints");
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        int metricsPort = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var metricsCfg = new ServerConfig { Port = 0, UdpEncryptionRequired = false, TcpEncryptionRequired = false, MetricsPort = metricsPort, MetricsListenAddress = "127.0.0.1", MaxConnectionsPerIp = 0, MaxConnectsPerIpPerMinute = 0, BanFile = null };
        var metricsServer = new GameServer(metricsCfg, new Logger { Min = LogLevel.Error });
        metricsServer.Start();
        using (var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(3) })
        {
            var health = await http.GetAsync($"http://127.0.0.1:{metricsPort}/healthz");
            Check(health.StatusCode == System.Net.HttpStatusCode.OK && await health.Content.ReadAsStringAsync() == "ok\n",
                  "health endpoint returns a successful response");
            var metrics = await http.GetAsync($"http://127.0.0.1:{metricsPort}/metrics");
            string metricsBody = await metrics.Content.ReadAsStringAsync();
            Check(metrics.StatusCode == System.Net.HttpStatusCode.OK &&
                  metricsBody.Contains("h3mp_object_sync_waiters 0") &&
                  metricsBody.Contains("h3mp_passthrough_packets_total") &&
                  metricsBody.Contains("h3mp_object_controller_routed_packets_total") &&
                  metricsBody.Contains("h3mp_tracked_room_routed_packets_total") &&
                  metricsBody.Contains("h3mp_udp_send_queue_drops_total") &&
                  metricsBody.Contains("h3mp_laser_updates_total") &&
                  metricsBody.Contains("h3mp_laser_invalid_states_total"),
                  "metrics endpoint includes object sync, controller and tracked-room routing, passthrough, UDP queue, and laser diagnostics");
            var missing = await http.GetAsync($"http://127.0.0.1:{metricsPort}/missing");
            Check(missing.StatusCode == System.Net.HttpStatusCode.NotFound,
                  "unknown metrics paths return 404 rather than server metrics");
        }
        await metricsServer.StopAsync();

        Section("Per-IP connection limit and bans");
        var limCfg = new ServerConfig { Port = 0, UdpEncryptionRequired = false, TcpEncryptionRequired = false, MaxClientCount = 4, MaxConnectionsPerIp = 2, MaxConnectsPerIpPerMinute = 0, BanFile = null };
        var lim = new GameServer(limCfg, new Logger { Min = LogLevel.Error });
        lim.Start();
        var (L1, _) = await Join(lim.Port, "l1", "S");
        var (L2, _) = await Join(lim.Port, "l2", "S");
        var L3 = await TestClient.ConnectAsync(lim.Port);
        Check(await L3.WaitClosed(1500), "third simultaneous connection from one IP is refused (MaxConnectionsPerIp = 2)");
        Check(L3.Tcp.Reader.Count == 0, "...without a welcome");
        L1.Dispose();
        await L2.ExpectTcp(ServerPackets.clientDisconnect, 3000);   // server has processed the leaver, slot is free
        var (L4, _) = await Join(lim.Port, "l4", "S");
        Check(L4.Id > 0, "a freed connection allowance can be used again");

        await OnLoop(lim, () => lim.Bans.Add(System.Net.IPAddress.Loopback));
        var L5 = await TestClient.ConnectAsync(lim.Port);
        Check(await L5.WaitClosed(1500), "banned IP is refused");
        await OnLoop(lim, () => lim.Bans.Remove(System.Net.IPAddress.Loopback));
        L4.Dispose();
        await Task.Delay(100);
        var (L6, _) = await Join(lim.Port, "l6", "S");
        Check(L6.Id > 0, "unbanned IP can join again");
        L2.Dispose(); L3.Dispose(); L4.Dispose(); L5.Dispose(); L6.Dispose();
        await lim.StopAsync();

        Section("Connection-rate limit");
        var rateCfg = new ServerConfig { Port = 0, UdpEncryptionRequired = false, TcpEncryptionRequired = false, MaxClientCount = 4, MaxConnectionsPerIp = 0, MaxConnectsPerIpPerMinute = 3, BanFile = null };
        var rate = new GameServer(rateCfg, new Logger { Min = LogLevel.Error });
        rate.Start();
        var rateClients = new List<TestClient>();
        for (int i = 0; i < 3; i++) rateClients.Add((await Join(rate.Port, "r" + i, "S")).c);
        var rateExtra = await TestClient.ConnectAsync(rate.Port);
        Check(await rateExtra.WaitClosed(1500), "fourth connection within a minute is refused (MaxConnectsPerIpPerMinute = 3)");
        foreach (var rc in rateClients) rc.Dispose();
        rateExtra.Dispose();
        await rate.StopAsync();

        Section("Packet flood cap");
        var floodCfg = new ServerConfig { Port = 0, UdpEncryptionRequired = false, TcpEncryptionRequired = false, MaxClientCount = 2, MaxConnectionsPerIp = 0, MaxConnectsPerIpPerMinute = 0, MaxPacketsPerSecond = 50, BanFile = null };
        var flood = new GameServer(floodCfg, new Logger { Min = LogLevel.Error });
        flood.Start();
        var (F1, _) = await Join(flood.Port, "f1", "S");
        var burst = Enumerable.Range(0, 200).SelectMany(i => new W(ClientPackets.ping).L(i).Framed()).ToArray();
        await F1.SendTcpRaw(burst);
        Check(await F1.WaitClosed(2000), "client sending more than MaxPacketsPerSecond is disconnected");
        F1.Dispose();
        await flood.StopAsync();

        Section("File logging and ban file");
        string logDir = Path.Combine(Path.GetTempPath(), "h3mp-selftest-" + Guid.NewGuid().ToString("N"));
        string logPath = Path.Combine(logDir, "sub", "server.log");
        var fileLog = new Logger { Sink = _ => { }, Min = LogLevel.Trace };
        fileLog.OpenFile(logPath);
        string firstRunLog = fileLog.FilePath!;
        fileLog.Info("hello file");
        fileLog.Trace("trace file");
        fileLog.Packet("in", 1, "welcomeReceived", 3, "TCP", 3,
                       new byte[] { 1, 2, 3 }, includePayload: true);
        string logText;
        using (var fs = new FileStream(firstRunLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var sr = new StreamReader(fs)) logText = sr.ReadToEnd();
        Check(logText.Contains("hello file") && logText.Contains("[INFO ]") && System.Text.RegularExpressions.Regex.IsMatch(logText, @"^\d{4}-\d{2}-\d{2} "),
              "log lines are written to the date-stamped file (creating its directory)");
        Check(Path.GetFileName(firstRunLog).StartsWith("server-", StringComparison.Ordinal) &&
              System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(firstRunLog), @"^server-\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}-\d{3}\.log$") &&
              logText.Contains("trace file"),
              "each log run has a date-and-time filename and captures Trace entries");
        Check(logText.Contains("packet in TCP client=3 id=1 name=welcomeReceived bytes=3") &&
              logText.Contains("hex=010203"),
              "trace packet logs include direction, transport, identity, size, and optional hex");
        fileLog.Dispose();

        var secondRunLog = new Logger { Sink = _ => { }, Min = LogLevel.Trace };
        secondRunLog.OpenFile(logPath);
        secondRunLog.Info("second run");
        string secondPath = secondRunLog.FilePath!;
        secondRunLog.Dispose();
        Check(firstRunLog != secondPath && File.ReadAllText(firstRunLog).Contains("hello file") &&
              File.ReadAllText(secondPath).Contains("second run"),
              "reopening the same base path creates a separate file without overwriting the previous run");

        string rotationBase = Path.Combine(logDir, "rotation.log");
        var rotationLog = new Logger { Sink = _ => { }, Min = LogLevel.Trace };
        rotationLog.OpenFile(rotationBase);
        string rotationPath = rotationLog.FilePath!;
        rotationLog.Info(new string('x', 10 * 1024 * 1024));
        Check(File.Exists(rotationPath) && File.Exists(rotationPath + ".1") &&
              new FileInfo(rotationPath + ".1").Length > 10 * 1024 * 1024,
              "a run exceeding 10 MB rotates to its own backup without affecting other runs");
        rotationLog.Dispose();

        string retentionBase = Path.Combine(logDir, "retention.log");
        var oldLog = new FileInfo(Path.Combine(logDir, "retention-2020-01-01_00-00-00-000.log"));
        oldLog.Create().Dispose();
        oldLog.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-30);
        var retentionLog = new Logger { Sink = _ => { }, Min = LogLevel.Trace };
        retentionLog.OpenFile(retentionBase, 1, 100);
        Check(!oldLog.Exists,
              "opening a log enforces configured age retention");
        retentionLog.Dispose();

        string banPath = Path.Combine(logDir, "bans.txt");
        File.WriteAllText(banPath, "# comment\n10.1.2.3\n::ffff:10.9.9.9  # mapped form\nnot-an-ip\n");
        var bl = new BanList(banPath);
        Check(bl.Count == 2 && bl.Contains(System.Net.IPAddress.Parse("10.1.2.3")) && bl.Contains(System.Net.IPAddress.Parse("10.9.9.9")),
              "ban file loads (comments and junk ignored, IPv4-mapped form normalized)");
        bl.Add(System.Net.IPAddress.Parse("10.5.5.5"));
        Check(new BanList(banPath).Contains(System.Net.IPAddress.Parse("10.5.5.5")), "bans persist across restarts");

        string blockedDir = Path.Combine(logDir, "not-a-directory");
        File.WriteAllText(blockedDir, "block");
        var failingBans = new BanList(Path.Combine(blockedDir, "bans.txt"));
        bool saveFailed = false;
        try { failingBans.Add(System.Net.IPAddress.Loopback); }
        catch (IOException) { saveFailed = true; }
        Check(saveFailed && !failingBans.Contains(System.Net.IPAddress.Loopback),
              "failed ban persistence is surfaced and does not leave a success-shaped in-memory ban");
        try { Directory.Delete(logDir, true); } catch { }

        Section("Graceful shutdown");
        var stopTask = server.StopAsync();
        bool sawClosed = false;
        while (await TestClient.Next(D.Tcp, 2000) is { } x) { if (x.id == (int)ServerPackets.serverClosed) { sawClosed = true; break; } }
        Check(sawClosed, "clients receive serverClosed");
        await stopTask;
        Check(await D.WaitClosed(1000), "connections are closed after shutdown");
        D.Dispose(); A.Dispose();
    }
}
catch (TestFailure ex)
{
    failures++;
    Console.WriteLine("  FAIL  " + ex.Message);
}
catch (Exception ex)
{
    failures++;
    Console.WriteLine("  ERROR " + ex);
}
finally
{
    if (tlsDirectory != null)
    {
        try { Directory.Delete(tlsDirectory, true); }
        catch { }
    }
}

Console.WriteLine($"\n{checks - failures} of {checks} checks passed" + (failures > 0 ? $" ({failures} FAILED)" : ""));
return failures == 0 ? 0 : 1;
