using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Net.Sockets;
using System.Linq;
using System.Threading.Channels;
using H3MP.DedicatedServer.Handlers;
using H3MP.DedicatedServer.Protocol;

namespace H3MP.DedicatedServer.Net;

/// <summary>
/// Dedicated H3MP server core. Same transport as the mod's in-game host (one TCP listener and one
/// UDP socket on the same port; slot IDs 1..MaxClientCount, ID 0 is the absent "host player"), but
/// with no Unity/game dependency.
///
/// Threading: socket tasks post work onto a bounded single-reader channel; TCP readers await capacity
/// and UDP datagrams are dropped on saturation. ONE loop task runs all handlers and the tick, so
/// server state (rooms, slots, queues) needs no locking.
/// </summary>
public sealed class GameServer
{
    public const int UdpMtu = 1300;   // same batching budget as upstream ServerSend.SendBatchedPackets
    private const int MaxQueuedLoopActions = 256;
    private const int MaxQueuedNetworkBytes = 64 * 1024 * 1024;
    private const long UdpDropLogIntervalMs = 10_000;

    public ServerConfig Config { get; }
    public Logger Log { get; }
    public Rooms Rooms { get; } = new();
    public ObjectRegistry Objects { get; } = new();
    public IReadOnlyDictionary<int, TNHSession> TNHSessions => _tnhSessions;
    public IReadOnlyCollection<int> SpectatorHosts => _spectatorHosts;
    public BanList Bans { get; }
    /// <summary>The port actually bound (differs from Config.Port when that is 0).</summary>
    public int Port { get; private set; }

    private readonly ClientConnection?[] _slots;                       // index 0 unused (host slot upstream)
    private readonly Dictionary<int, int> _activeInstances = new();    // instance -> player count (needed for TNH later)
    private readonly Dictionary<int, List<int>> _clientsWaitingUpDate = new();
    private readonly Dictionary<int, List<int>> _loadingClientsWaitingFrom = new();    // instance -> player count (needed for TNH later)
    private readonly Dictionary<int, TNHSession> _tnhSessions = new();
    private readonly HashSet<int> _standaloneInstances = new();
    private int _nextInstance = 1;
    private readonly HashSet<int> _spectatorHosts = new();
    private readonly HashSet<int> _availableSpectatorHosts = new();
    private readonly Dictionary<int, int> _spectatorHostByController = new();
    private readonly Dictionary<int, int> _spectatorHostControllers = new();
    /// <summary>Negotiated custom (mod-API) packet types: handler ID -> assigned wire index.</summary>
    private readonly Dictionary<string, int> _customPacketTypes = new();
    /// <summary>Reverse lookup: wire index -> handler ID.</summary>
    private readonly Dictionary<int, string> _customPacketTypeByIndex = new();
    private int _nextCustomPacketIndex;
    private readonly Dictionary<int, long> _customPackets = new();
    private readonly Dictionary<int, long> _unhandled = new();
    private readonly Dictionary<int, long> _passthrough = new();
    private readonly Dictionary<int, long> _controllerRouted = new();
    internal FeatureService Features { get; }
    private readonly Dictionary<int, long> _trackedRoomRouted = new();
    private readonly Dictionary<string, long> _udpDrops = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _nextUdpDropLogMsByReason = new(StringComparer.Ordinal);
    private readonly ClientHandlers _handlers = new();
    private readonly Channel<LoopWork> _loop = Channel.CreateBounded<LoopWork>(
        new BoundedChannelOptions(MaxQueuedLoopActions)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });
    private readonly NetworkByteBudget _queuedNetworkBytes = new(MaxQueuedNetworkBytes);
    private readonly CancellationTokenSource _cts = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<Task> _tasks = new();
    private readonly SemaphoreSlim _metricsSlots = new(32);
    private IndexServerClient? _indexServerClient;
    private bool _indexServerListed;
    private int _indexServerGeneration;
    private TcpListener? _tcp;
    private UdpClient? _udp;
    private HttpListener? _metrics;
    internal X509Certificate2? GameTlsCertificate { get; private set; }
    private int _tickQueued;
    private readonly Dictionary<System.Net.IPAddress, Queue<long>> _recentConnects = new();   // source IP -> recent connect times (ms)
    private long _lastSweepMs;
    private int _rejectedSinceSweep;
    private long _udpQueueDrops;
    private long _udpSendQueueDrops;
    private long _laserUpdates;
    private long _laserInvalidStates;

    private readonly record struct LoopWork(Action Action, int NetworkBytes);

    private sealed class NetworkByteBudget
    {
        private readonly object _gate = new();
        private readonly Queue<(int Bytes, TaskCompletionSource Ready)> _waiters = new();
        private int _available;

        public NetworkByteBudget(int capacity)
        {
            _available = capacity;
        }

        public bool TryReserve(int bytes)
        {
            lock (_gate)
            {
                if (_waiters.Count > 0 || bytes > _available) return false;
                _available -= bytes;
                return true;
            }
        }

        public ValueTask ReserveAsync(int bytes)
        {
            lock (_gate)
            {
                if (_waiters.Count == 0 && bytes <= _available)
                {
                    _available -= bytes;
                    return ValueTask.CompletedTask;
                }

                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Enqueue((bytes, ready));
                return new ValueTask(ready.Task);
            }
        }

        public void Release(int bytes)
        {
            lock (_gate)
            {
                _available += bytes;
                while (_waiters.TryPeek(out var waiter) && waiter.Bytes <= _available)
                {
                    _waiters.Dequeue();
                    _available -= waiter.Bytes;
                    waiter.Ready.TrySetResult();
                }
            }
        }
    }

    public GameServer(ServerConfig config, Logger? log = null)
    {
        config.Normalize();
        Config = config;
        Log = log ?? new Logger();
        Bans = new BanList(config.BanFile);
        if (!string.IsNullOrEmpty(Bans.LoadError))
            Log.Warn($"Could not load ban file \"{Logger.Clean(config.BanFile)}\": {Bans.LoadError}");
        _slots = new ClientConnection?[config.MaxClientCount + 1];
        Features = new FeatureService(this);
    }

    internal void LogOutgoingPacket(ClientConnection connection, int id, ReadOnlySpan<byte> payload)
    {
        string name = Enum.IsDefined(typeof(ServerPackets), id)
            ? ((ServerPackets)id).ToString()
            : "unknown";
        Log.Packet("out", id, name, connection.Id, "TCP", payload.Length,
                   payload, Config.LogPacketPayloads);
    }

    public long NowMs => _clock.ElapsedMilliseconds;
    public int PlayerCount => Registered().Count();
    public int PendingObjectSyncCount => _clientsWaitingUpDate.Values.Sum(destinations => destinations.Count);
    public long UdpSendQueueDrops => Interlocked.Read(ref _udpSendQueueDrops);

    internal void RelayRoomPacket(ClientConnection from, int packetId, ReadOnlySpan<byte> remainder, int trackedId)
    {
        if (from.Player == null) return;
        byte[] framed = Packet.Create(packetId).Write(trackedId).WriteRaw(remainder).ToFramed();
        foreach (int otherId in Rooms.In(from.Player.Scene, from.Player.Instance))
        {
            if (otherId == from.Id) continue;
            GetConnection(otherId)?.SendTcp(framed);
        }
    }

    // ------------------------------------------------------------------ lifecycle

    public void Start()
    {
        if (!string.IsNullOrEmpty(Config.JoinPassword) && !Config.JoinChallengeEnabled)
            throw new InvalidOperationException(
                "JoinPassword requires JoinChallengeEnabled=true; plaintext password authentication is not supported.");

        if ((Config.UdpEncryptionRequired || Config.TcpEncryptionRequired) &&
            (string.IsNullOrEmpty(Config.JoinPassword) ||
             System.Text.Encoding.UTF8.GetByteCount(Config.JoinPassword) < 16 ||
             !Config.JoinChallengeEnabled))
            throw new InvalidOperationException(
                "Secure TCP/UDP transport is required by default. Configure JoinPassword with at least 16 UTF-8 bytes and keep JoinChallengeEnabled=true. " +
                "Disable the encryption-required options only to allow insecure legacy clients.");

        bool gameTlsRequired = Config.TcpEncryptionRequired || !string.IsNullOrEmpty(Config.JoinPassword);
        if (gameTlsRequired)
        {
            try
            {
                GameTlsCertificate = LoadOrCreateGameTlsCertificate(out bool generated);
                if (!GameTlsCertificate.HasPrivateKey)
                    throw new InvalidOperationException("The configured game TLS certificate has no private key.");
                if (DateTime.UtcNow < GameTlsCertificate.NotBefore.ToUniversalTime() ||
                    DateTime.UtcNow > GameTlsCertificate.NotAfter.ToUniversalTime())
                    throw new InvalidOperationException("The configured game TLS certificate is not currently valid.");
                if (generated)
                    Log.Warn($"No game TLS certificate was found; generated a self-signed certificate at \"{Logger.Clean(Config.GameTlsCertificatePath)}\". Restrict access to this private-key file.");
            }
            catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(
                    $"Could not load or generate game TLS certificate \"{Config.GameTlsCertificatePath ?? "game-server.pfx"}\": {ex.Message}", ex);
            }

            string fingerprint = Convert.ToHexString(SHA256.HashData(GameTlsCertificate.RawData));
            Log.Info($"Game TCP TLS enabled; certificate SHA-256 fingerprint: {fingerprint}");
        }

        if (!IPAddress.TryParse(Config.ListenAddress, out var listen))
            throw new ArgumentException($"ListenAddress \"{Config.ListenAddress}\" is not an IP address.");
        bool v6 = listen.AddressFamily == AddressFamily.InterNetworkV6;

        _tcp = new TcpListener(listen, Config.Port);
        if (v6) _tcp.Server.DualMode = true;       // "::" accepts IPv4 clients too (as IPv4-mapped addresses)
        _tcp.Start();
        Port = ((IPEndPoint)_tcp.LocalEndpoint).Port;
        if (v6)
        {
            _udp = new UdpClient(AddressFamily.InterNetworkV6);
            _udp.Client.DualMode = true;
            _udp.Client.Bind(new IPEndPoint(listen, Port));
        }
        else _udp = new UdpClient(new IPEndPoint(listen, Port));

        Log.Info($"\"{Logger.Clean(Config.ServerName)}\" listening on port {Port} (TCP+UDP), " +
                 $"max {Config.MaxClientCount} players, tick rate {Config.TickRate}.");
        Log.Info($"Diagnostics: level={Logger.Clean(Config.MinimumLogLevel, 16)}, " +
                 $"file={(Log.FilePath == null ? "disabled" : Path.GetFullPath(Log.FilePath))}, " +
                 $"packetPayloads={(Config.LogPacketPayloads ? "enabled" : "disabled")}.");
        Log.Info($"Protocol target: H3MP {ProtocolCompatibility.TargetH3mpVersion} " +
                 $"({Enum.GetValues<ClientPackets>().Length} client and {Enum.GetValues<ServerPackets>().Length} server packet IDs; client version is not negotiated).");
        Log.Info($"UDP transport security: {(Config.UdpEncryptionRequired ? "required" : "legacy-compatible (insecure clients allowed)")}");
        Log.Info($"TCP transport security: {(Config.TcpEncryptionRequired ? "required" : "legacy-compatible (insecure clients allowed)")}");

        _tasks.Add(Task.Run(RunLoopAsync));
        _tasks.Add(Task.Run(AcceptLoopAsync));
        _tasks.Add(Task.Run(UdpReceiveLoopAsync));
        _tasks.Add(Task.Run(TickLoopAsync));
        if (Config.MetricsPort > 0) _tasks.Add(Task.Run(MetricsLoopAsync));
        if (Config.IndexServerEnabled)
        {
            _indexServerClient = new IndexServerClient(this, Log, Config);
            _tasks.Add(_indexServerClient.RunAsync(_cts.Token));
        }
    }

    private X509Certificate2 LoadOrCreateGameTlsCertificate(out bool generated)
    {
        string path = Path.GetFullPath(Config.GameTlsCertificatePath ?? "game-server.pfx");
        Config.GameTlsCertificatePath = path;
        if (File.Exists(path))
        {
            generated = false;
            return LoadGameTlsCertificate(path);
        }

        X509Certificate2 certificate = CreateGameTlsCertificate();
        bool keepCertificate = false;
        byte[] pfx = certificate.Export(
            X509ContentType.Pfx, Config.GameTlsCertificatePassword ?? string.Empty);
        try
        {
            try
            {
                SaveGeneratedGameTlsCertificate(path, pfx);
            }
            catch (IOException) when (File.Exists(path))
            {
                generated = false;
                return LoadGameTlsCertificate(path);
            }

            generated = true;
            keepCertificate = true;
            return certificate;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
            if (!keepCertificate) certificate.Dispose();
        }
    }

    private X509Certificate2 LoadGameTlsCertificate(string path)
        => new(path, Config.GameTlsCertificatePassword, X509KeyStorageFlags.EphemeralKeySet);

    private static X509Certificate2 CreateGameTlsCertificate()
    {
        using RSA rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=H3MP Dedicated Server", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        var enhancedKeyUsage = new OidCollection
        {
            new("1.3.6.1.5.5.7.3.1")
        };
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(enhancedKeyUsage, false));
        var subjectAlternativeNames = new SubjectAlternativeNameBuilder();
        subjectAlternativeNames.AddDnsName("localhost");
        request.CertificateExtensions.Add(subjectAlternativeNames.Build());
        return request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(2));
    }

    private static void SaveGeneratedGameTlsCertificate(string path, byte[] pfx)
    {
        string directory = Path.GetDirectoryName(path)
            ?? throw new IOException("Could not determine the game TLS certificate directory.");
        Directory.CreateDirectory(directory);
        string temporaryPath = Path.Combine(
            directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporaryPath, options))
            {
                stream.Write(pfx);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, path);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    public async Task StopAsync()
    {
        Log.Info("Shutting down...");
        await PostAsync(() =>
        {
            if (_indexServerListed)
                _indexServerClient?.Unlist(_indexServerGeneration);
            _indexServerListed = false;
            _indexServerGeneration = 0;
        });
        await PostAsync(() => ServerSend.ServerClosed(this));
        await Task.Delay(250);                       // give the serverClosed packets a moment to flush
        await PostAsync(() => { foreach (var c in _slots) c?.Close(); });
        await Task.Delay(50);

        _cts.Cancel();
        try { _tcp?.Stop(); } catch { }
        try { _udp?.Close(); } catch { }
        try { _metrics?.Stop(); } catch { }
        _loop.Writer.TryComplete();
        await Task.WhenAny(Task.WhenAll(_tasks), Task.Delay(2000));
        GameTlsCertificate?.Dispose();
        GameTlsCertificate = null;
        Log.Info("Server stopped.");
    }

    /// <summary>Run an action on the game-loop thread. Safe to call from any thread.</summary>
    public bool Post(Action action) => _loop.Writer.TryWrite(new LoopWork(action, 0));

    public async ValueTask<bool> PostAsync(Action action)
    {
        try
        {
            await _loop.Writer.WriteAsync(new LoopWork(action, 0)).ConfigureAwait(false);
            return true;
        }
        catch (ChannelClosedException) { return false; }
    }

    internal bool TryPostNetwork(Action action, int networkBytes)
    {
        if (networkBytes < 0 || networkBytes > MaxQueuedNetworkBytes) return false;
        if (networkBytes > 0 && !_queuedNetworkBytes.TryReserve(networkBytes)) return false;
        if (_loop.Writer.TryWrite(new LoopWork(action, networkBytes))) return true;
        if (networkBytes > 0) _queuedNetworkBytes.Release(networkBytes);
        return false;
    }

    internal async ValueTask<bool> PostNetworkAsync(Action action, int networkBytes)
    {
        if (networkBytes < 0 || networkBytes > MaxQueuedNetworkBytes) return false;
        bool reserved = false;
        try
        {
            if (networkBytes > 0)
            {
                await _queuedNetworkBytes.ReserveAsync(networkBytes).ConfigureAwait(false);
                reserved = true;
            }
            await _loop.Writer.WriteAsync(new LoopWork(action, networkBytes)).ConfigureAwait(false);
            reserved = false;
            return true;
        }
        catch (ChannelClosedException) { return false; }
        finally
        {
            if (reserved) _queuedNetworkBytes.Release(networkBytes);
        }
    }

    internal void RequestDisconnect(ClientConnection connection, string reason)
        => _ = PostNetworkAsync(() => Disconnect(connection, reason), 0);

    // ------------------------------------------------------------------ background tasks

    private async Task MetricsLoopAsync()
    {
        if (!IPAddress.TryParse(Config.MetricsListenAddress, out var address))
        {
            Log.Error($"Could not start metrics listener: invalid address {Config.MetricsListenAddress}");
            return;
        }

        _metrics = new HttpListener();
        string prefix = $"http://{address}:{Config.MetricsPort}/";
        _metrics.Prefixes.Add(prefix);
        try { _metrics.Start(); }
        catch (HttpListenerException ex)
        {
            Log.Error($"Could not start metrics listener on {prefix}: {ex.Message}");
            return;
        }
        if (IPAddress.IsLoopback(address))
            Log.Info($"Metrics listener started on {prefix}.");
        else
            Log.Warn($"Metrics listener started on {prefix} without authentication; restrict access to trusted networks.");

        while (!_cts.IsCancellationRequested)
        {
            HttpListenerContext context;
            try { context = await _metrics.GetContextAsync().ConfigureAwait(false); }
            catch (HttpListenerException) { break; }
            catch (ObjectDisposedException) { break; }
            if (!_metricsSlots.Wait(0))
            {
                try
                {
                    context.Response.StatusCode = 503;
                    context.Response.Close();
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
                {
                    Log.Debug($"Could not return metrics overload response: {ex.Message}");
                }
                continue;
            }
            _ = ServeMetricsContextAsync(context);
        }
    }

    private async Task ServeMetricsContextAsync(HttpListenerContext context)
    {
        try
        {
            if (!string.Equals(context.Request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = 405;
                context.Response.Headers[HttpResponseHeader.Allow] = "GET";
                return;
            }

            string path = context.Request.Url?.AbsolutePath ?? "/";
            string body;
            string contentType;
            if (path == "/healthz")
            {
                body = "ok\n";
                contentType = "text/plain";
            }
            else if (path == "/metrics")
            {
                var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!Post(() => tcs.TrySetResult(BuildMetrics())))
                {
                    context.Response.StatusCode = 503;
                    return;
                }
                body = await tcs.Task.WaitAsync(_cts.Token).ConfigureAwait(false);
                contentType = "text/plain; version=0.0.4";
            }
            else
            {
                context.Response.StatusCode = 404;
                return;
            }

            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(body);
            context.Response.StatusCode = 200;
            context.Response.ContentType = contentType;
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException)
        {
            Log.Debug($"Metrics request ended before its response completed: {ex.Message}");
        }
        catch (Exception ex)
        {
            Log.Error($"Metrics request failed: {ex}");
        }
        finally
        {
            try { context.Response.Close(); }
            catch (Exception ex) { Log.Debug($"Could not close metrics response: {ex.Message}"); }
            _metricsSlots.Release();
        }
    }

    private string BuildMetrics()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("# HELP h3mp_players_connected Current connected players.");
        sb.AppendLine("# TYPE h3mp_players_connected gauge");
        sb.AppendLine($"h3mp_players_connected {PlayerCount}");
        sb.AppendLine("# HELP h3mp_object_registry_entries Objects currently tracked.");
        sb.AppendLine("# TYPE h3mp_object_registry_entries gauge");
        sb.AppendLine($"h3mp_object_registry_entries {Objects.Count}");
        sb.AppendLine("# HELP h3mp_object_registry_bytes Bytes retained by the tracked-object cache.");
        sb.AppendLine("# TYPE h3mp_object_registry_bytes gauge");
        sb.AppendLine($"h3mp_object_registry_bytes {Objects.CachedBytes}");
        sb.AppendLine("# HELP h3mp_object_sync_waiters Peer object-sync responses still pending.");
        sb.AppendLine("# TYPE h3mp_object_sync_waiters gauge");
        sb.AppendLine($"h3mp_object_sync_waiters {PendingObjectSyncCount}");
        sb.AppendLine("# HELP h3mp_connections_open Open TCP connections.");
        sb.AppendLine("# TYPE h3mp_connections_open gauge");
        sb.AppendLine($"h3mp_connections_open {Connections().Count()}");
        sb.AppendLine("# HELP h3mp_udp_datagrams_dropped_total UDP datagrams discarded by validation.");
        sb.AppendLine("# TYPE h3mp_udp_datagrams_dropped_total counter");
        foreach (var pair in _udpDrops)
            sb.AppendLine($"h3mp_udp_datagrams_dropped_total{{reason=\"{pair.Key}\"}} {pair.Value}");
        sb.AppendLine("# HELP h3mp_udp_queue_drops_total UDP datagrams dropped when bounded game-loop work is full.");
        sb.AppendLine("# TYPE h3mp_udp_queue_drops_total counter");
        sb.AppendLine($"h3mp_udp_queue_drops_total {Interlocked.Read(ref _udpQueueDrops)}");
        sb.AppendLine("# HELP h3mp_udp_send_queue_drops_total UDP packets dropped because a client's outbound queue is full.");
        sb.AppendLine("# TYPE h3mp_udp_send_queue_drops_total counter");
        sb.AppendLine($"h3mp_udp_send_queue_drops_total {Interlocked.Read(ref _udpSendQueueDrops)}");
        sb.AppendLine("# HELP h3mp_laser_updates_total H3MPV2 laser attachment updates observed.");
        sb.AppendLine("# TYPE h3mp_laser_updates_total counter");
        sb.AppendLine($"h3mp_laser_updates_total {Interlocked.Read(ref _laserUpdates)}");
        sb.AppendLine("# HELP h3mp_laser_invalid_states_total Invalid H3MPV2 laser states observed.");
        sb.AppendLine("# TYPE h3mp_laser_invalid_states_total counter");
        sb.AppendLine($"h3mp_laser_invalid_states_total {Interlocked.Read(ref _laserInvalidStates)}");
        sb.AppendLine("# HELP h3mp_unhandled_packets_total Unhandled client packet occurrences.");
        sb.AppendLine("# TYPE h3mp_unhandled_packets_total counter");
        foreach (var pair in _unhandled)
            sb.AppendLine($"h3mp_unhandled_packets_total{{packet=\"{pair.Key}\"}} {pair.Value}");
        sb.AppendLine("# HELP h3mp_passthrough_packets_total Unvalidated packets relayed by the experimental passthrough.");
        sb.AppendLine("# TYPE h3mp_passthrough_packets_total counter");
        foreach (var pair in _passthrough)
            sb.AppendLine($"h3mp_passthrough_packets_total{{packet=\"{((ClientPackets)pair.Key)}\"}} {pair.Value}");
        sb.AppendLine("# HELP h3mp_object_controller_routed_packets_total Packets routed to tracked-object controllers.");
        sb.AppendLine("# TYPE h3mp_object_controller_routed_packets_total counter");
        foreach (var pair in _controllerRouted)
            sb.AppendLine($"h3mp_object_controller_routed_packets_total{{packet=\"{((ClientPackets)pair.Key)}\"}} {pair.Value}");
        sb.AppendLine("# HELP h3mp_tracked_room_routed_packets_total Validated tracked-object packets relayed to the object's room.");
        sb.AppendLine("# TYPE h3mp_tracked_room_routed_packets_total counter");
        foreach (var pair in _trackedRoomRouted)
            sb.AppendLine($"h3mp_tracked_room_routed_packets_total{{packet=\"{((ClientPackets)pair.Key)}\"}} {pair.Value}");
        return sb.ToString();
    }

    private async Task RunLoopAsync()
    {
        try
        {
            await foreach (var work in _loop.Reader.ReadAllAsync())
            {
                try { work.Action(); }
                catch (Exception ex) { Log.Error("Unhandled error on game loop: " + ex); }
                finally
                {
                    if (work.NetworkBytes > 0)
                        _queuedNetworkBytes.Release(work.NetworkBytes);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _tcp!.AcceptTcpClientAsync(_cts.Token); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException ex) { Log.Debug("Accept failed: " + ex.Message); await Task.Delay(10); continue; }
            if (!await PostNetworkAsync(() => OnAccepted(client), 0))
                client.Close();
        }
    }

    private async Task UdpReceiveLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try { r = await _udp!.ReceiveAsync(_cts.Token); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException ex)
            {
                // e.g. Windows reports ICMP "port unreachable" from a vanished client as a receive error.
                Log.Debug("UDP receive error: " + ex.Message);
                await Task.Delay(10);
                continue;
            }
            if (!TryPostNetwork(() => OnUdpDatagram(r.Buffer, r.RemoteEndPoint), r.Buffer.Length))
            {
                long dropped = Interlocked.Increment(ref _udpQueueDrops);
                if (dropped == 1 || dropped % 100 == 0)
                    Log.Debug($"Dropped UDP datagrams because the game-loop queue is full: {dropped}.");
            }
        }
    }

    private async Task TickLoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(1000.0 / Config.TickRate));
        try
        {
            while (await timer.WaitForNextTickAsync(_cts.Token))
            {
                if (Interlocked.Exchange(ref _tickQueued, 1) == 1) continue;   // loop is behind; don't pile up ticks
                if (!Post(() => { Volatile.Write(ref _tickQueued, 0); Tick(); }))
                    Volatile.Write(ref _tickQueued, 0);
            }
        }
        catch (OperationCanceledException) { }
    }

    // ------------------------------------------------------------------ loop-thread handlers

    private void OnAccepted(TcpClient tcp)
    {
        if (tcp.Client.RemoteEndPoint is not IPEndPoint remoteEp) { try { tcp.Close(); } catch { } return; }   // already gone
        string remote = remoteEp.ToString();

        string? reject = RejectReason(BanList.Norm(remoteEp.Address), NowMs);
        if (reject != null)
        {
            _rejectedSinceSweep++;
            Log.Debug($"{remote} refused: {reject}.");
            try { tcp.Close(); } catch { }
            return;
        }

        for (int id = 1; id < _slots.Length; id++)
        {
            if (_slots[id] != null) continue;
            tcp.NoDelay = true;
            var conn = new ClientConnection(this, id, tcp, NowMs,
                Config.TcpEncryptionRequired || !string.IsNullOrEmpty(Config.JoinPassword));
            _slots[id] = conn;
            conn.Start();
            Log.Info($"Incoming connection from {remote} assigned slot {id}.");
            ServerSend.Welcome(this, conn);
            return;
        }
        Log.Warn($"{remote} refused: server full.");
        try { tcp.Close(); } catch { }
    }

    /// <summary>Why a new connection from <paramref name="ip"/> must be refused, or null to accept it.</summary>
    private string? RejectReason(IPAddress ip, long now)
    {
        if (Bans.Contains(ip)) return "banned";

        if (Config.MaxConnectionsPerIp > 0)
        {
            int open = 0;
            for (int id = 1; id < _slots.Length; id++)
                if (_slots[id] is { Closed: false } c && c.RemoteAddress.Equals(ip)) open++;
            if (open >= Config.MaxConnectionsPerIp) return "too many simultaneous connections from this address";
        }

        if (Config.MaxConnectsPerIpPerMinute > 0)
        {
            if (!_recentConnects.TryGetValue(ip, out var q)) _recentConnects[ip] = q = new Queue<long>();
            while (q.Count > 0 && now - q.Peek() > 60_000) q.Dequeue();
            if (q.Count >= Config.MaxConnectsPerIpPerMinute) return "connecting too fast";
            q.Enqueue(now);
        }
        return null;
    }

    private void SweepConnectTracking(long now)
    {
        foreach (var ip in _recentConnects.Keys.ToList())
        {
            var q = _recentConnects[ip];
            while (q.Count > 0 && now - q.Peek() > 60_000) q.Dequeue();
            if (q.Count == 0) _recentConnects.Remove(ip);
        }
        if (_rejectedSinceSweep > 0)
        {
            Log.Info($"Refused {_rejectedSinceSweep} connection attempt(s) in the last minute (bans / per-IP limits). Run with -v for details.");
            _rejectedSinceSweep = 0;
        }
    }

    private void OnUdpDatagram(byte[] data, IPEndPoint ep)
    {
        // Secure client -> server UDP: [int32 clientId][authenticated encrypted record].
        // Legacy framing is accepted only when UdpEncryptionRequired is explicitly disabled.
        if (data.Length < 4) { RecordUdpDrop("short_header", ep); return; }
        if (data.Length > UdpMtu) { RecordUdpDrop("oversized_datagram", ep); return; }
        int id = BinaryPrimitives.ReadInt32LittleEndian(data);
        if (id <= 0 || id >= _slots.Length) { RecordUdpDrop("invalid_client_id", ep); return; }
        var conn = _slots[id];
        if (conn == null || conn.Closed) { RecordUdpDrop("unknown_client", ep); return; }

        if (conn.Player == null)
        {
            if (!Config.UdpEncryptionRequired && conn.UdpCrypto == null && data.Length == sizeof(int))
            {
                if (!BanList.Norm(ep.Address).Equals(conn.RemoteAddress))
                {
                    RecordUdpDrop("endpoint_ip_mismatch", ep);
                    return;
                }
                if (conn.UdpEndPoint == null)
                {
                    conn.UdpEndPoint = ep;
                    Log.Debug($"UDP bound for legacy client {id} at {ep} before TCP handshake.");
                }
                else if (!conn.UdpEndPoint.Equals(ep))
                    RecordUdpDrop("endpoint_mismatch", ep);
                return;
            }
            RecordUdpDrop("pre_handshake", ep);
            return;
        }
        byte[] payload;
        if (conn.UdpCrypto != null)
        {
            if (conn.UdpEndPoint != null && !conn.UdpEndPoint.Equals(ep))
            {
                RecordUdpDrop("endpoint_mismatch", ep);
                return;
            }
            if (data.Length <= sizeof(int))
            {
                RecordUdpDrop("short_secure_record", ep);
                return;
            }
            UdpDecryptStatus status = conn.UdpCrypto.TryDecryptClientDatagram(id, data.AsSpan(sizeof(int)).ToArray(), out payload);
            if (status != UdpDecryptStatus.Success)
            {
                RecordUdpDrop(status switch
                {
                    UdpDecryptStatus.Replay => "secure_replay",
                    UdpDecryptStatus.AuthenticationFailed => "secure_authentication",
                    _ => "secure_malformed",
                }, ep);
                return;
            }
        }
        else
        {
            if (Config.UdpEncryptionRequired)
            {
                RecordUdpDrop("secure_transport_required", ep);
                return;
            }
            if (data.Length == sizeof(int))
            {
                if (!BanList.Norm(ep.Address).Equals(conn.RemoteAddress))
                {
                    RecordUdpDrop("endpoint_ip_mismatch", ep);
                    return;
                }
                if (conn.UdpEndPoint == null)
                {
                    conn.UdpEndPoint = ep;
                    Log.Debug($"UDP bound for legacy client {id} at {ep}");
                }
                else if (!conn.UdpEndPoint.Equals(ep))
                    RecordUdpDrop("endpoint_mismatch", ep);
                return;
            }
            if (conn.UdpEndPoint != null && !conn.UdpEndPoint.Equals(ep))
            {
                RecordUdpDrop("endpoint_mismatch", ep);
                return;
            }
            if (data.Length < 8) { RecordUdpDrop("short_payload_header", ep); return; }
            int legacyLength = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
            if (legacyLength <= 0 || legacyLength != data.Length - 8)
            {
                RecordUdpDrop("invalid_payload_length", ep);
                return;
            }
            payload = data.AsSpan(sizeof(int), data.Length - sizeof(int)).ToArray();
        }

        if (conn.UdpEndPoint == null)
        {
            if (!BanList.Norm(ep.Address).Equals(conn.RemoteAddress))
            {
                RecordUdpDrop("endpoint_ip_mismatch", ep);
                return;
            }
            conn.UdpEndPoint = ep;
            Log.Debug($"UDP bound for client {id} at {ep} (authenticated={conn.UdpCrypto != null})");
        }

        if (payload.Length < sizeof(int)) { RecordUdpDrop("short_payload_header", ep); return; }
        int len = BinaryPrimitives.ReadInt32LittleEndian(payload);
        if (len <= 0 || len != payload.Length - sizeof(int))
        {
            RecordUdpDrop("invalid_payload_length", ep);
            return;
        }
        payload = payload.AsSpan(sizeof(int), len).ToArray();
        if (Config.UdpReplayWindowSeconds > 0)
        {
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload));
            long now = NowMs;
            conn.RecentUdpPayloads.RemoveAll(entry => now - entry.SeenAtMs > Config.UdpReplayWindowSeconds * 1000L);
            if (conn.RecentUdpPayloads.Any(entry => entry.Hash == hash))
            {
                RecordUdpDrop("duplicate_replay", ep);
                return;
            }
            conn.RecentUdpPayloads.Add((hash, now));
            if (conn.RecentUdpPayloads.Count > 256)
                conn.RecentUdpPayloads.RemoveAt(0);
        }
        HandlePacket(conn, payload, udp: true);
    }

    private void RecordUdpDrop(string reason, IPEndPoint endpoint)
    {
        _udpDrops.TryGetValue(reason, out long count);
        _udpDrops[reason] = ++count;
        long now = NowMs;
        if (!_nextUdpDropLogMsByReason.TryGetValue(reason, out long nextLogMs) || now >= nextLogMs)
        {
            _nextUdpDropLogMsByReason[reason] = now + UdpDropLogIntervalMs;
            Log.Debug($"Dropped UDP datagram reason={reason} remote={endpoint} count={count}.");
        }
    }

    internal void HandlePacket(ClientConnection conn, byte[] payload, bool udp, int depth = 0)
    {
        if (conn.Closed) return;

        if (Config.MaxPacketsPerSecond > 0)
        {
            // Fixed one-second window. Counts every packet, including each item inside a batch and
            // packets this build does not implement (those cost CPU and were previously unlimited).
            long now = NowMs;
            if (now - conn.RateWindowStartMs >= 1000) { conn.RateWindowStartMs = now; conn.PacketsInWindow = 0; }
            if (++conn.PacketsInWindow > Config.MaxPacketsPerSecond)
            {
                Disconnect(conn, $"packet flood (> {Config.MaxPacketsPerSecond}/s)");
                return;
            }
        }

        Packet p = Packet.Parse(payload);
        int id;
        try { id = p.ReadInt(); }
        catch (ProtocolException) { return; }

        string packetName = Enum.IsDefined(typeof(ClientPackets), id)
            ? ((ClientPackets)id).ToString()
            : "unknown";
        bool emptyUdpBatch = udp && id == (int)ClientPackets.batchedPacket && p.UnreadLength == 0;
        if (!emptyUdpBatch)
            Log.Packet("in", id, packetName, conn.Id, udp ? "UDP" : "TCP",
                       payload.Length, payload, Config.LogPacketPayloads);

        if (id < 0)
        {
            // Custom (mod-API) packet IDs negotiated via registerCustomPacketType.
            if (TryHandleCustomPacket(conn, id, p)) return;
            Log.Debug($"Ignoring unregistered custom packet {id} from client {conn.Id}");
            return;
        }

        // Before the welcome handshake completes only welcomeReceived / ping make sense.
        if (conn.Player == null && id != (int)ClientPackets.welcomeReceived && id != (int)ClientPackets.ping)
        {
            Log.Debug($"Dropping pre-welcome packet {id} from client {conn.Id}");
            return;
        }

        if (!_handlers.TryGet(id, out var handler))
        {
            if (Config.PassthroughRelay && TryPassthrough(conn, id, p)) return;
            NoteUnhandled(conn, id);
            return;
        }

        try { handler(this, conn, p, depth); }
        catch (ProtocolException ex)
        {
            Log.Warn($"Malformed {(ClientPackets)id} from client {conn.Id}: {ex.Message}");
            if (++conn.BadPackets >= 20) Disconnect(conn, "too many malformed packets");
        }
    }

    private static readonly Dictionary<int, int> _passMap = BuildPassMap();

    private static Dictionary<int, int> BuildPassMap()
    {
        var map = new Dictionary<int, int>();
        var serverByName = Enum.GetValues<ServerPackets>()
            .GroupBy(v => v.ToString(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (int)g.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var cp in Enum.GetValues<ClientPackets>())
        {
            string name = cp.ToString();
            if (name is "registerCustomPacketType" or "addNonSyncScene" or "minigunFire" or
                "welcomeReceived" or "clientDisconnect" or "batchedPacket")
                continue;
            if (serverByName.TryGetValue(name, out int serverId))
                map[(int)cp] = serverId;
        }
        return map;
    }

    /// <summary>Experimental raw relay for packets that have no real handler.</summary>
    private bool TryPassthrough(ClientConnection conn, int id, Packet p)
    {
        if (!Config.PassthroughRelay || conn.Player == null || !_passMap.TryGetValue(id, out int serverId))
            return false;

        var room = Rooms.In(conn.Player.Scene, conn.Player.Instance);
        if (room.Count <= 1)
            return true;

        _passthrough.TryGetValue(id, out long count);
        _passthrough[id] = count + 1;
        byte[] framed = Packet.Create(serverId).WriteRaw(p.PeekRemaining()).ToFramed();
        foreach (int other in room)
        {
            if (other != conn.Player.Id)
            {
                var target = GetConnection(other);
                if (target == null) continue;
                if (id == (int)ClientPackets.trackedObjects)
                    QueueUdp(target, framed);
                else
                    target.SendTcp(framed);
            }
        }
        return true;
    }

    /// <summary>
    /// Routes a negotiated custom (mod-API) packet to the other players in the sender's room.
    /// Wire layout: id == -1 carries [string handlerID][payload]; id <= -2 is an indexed custom
    /// packet where index = id * -1 - 2. The wire ID is preserved on relay so receiving clients
    /// can resolve it to their handler via the welcome/advertised mapping.
    /// </summary>
    private bool TryHandleCustomPacket(ClientConnection conn, int id, Packet p)
    {
        if (conn.Player == null) return false;

        int index;
        int wireId;
        string? handlerID = null;
        if (id == -1)
        {
            // Named custom packet: [string handlerID][payload].
            if (p.UnreadLength < 4) return false;
            handlerID = p.ReadString();
            if (handlerID.Length > 256) return false;
            if (!_customPacketTypes.TryGetValue(handlerID, out index)) return false;
            wireId = index * -1 - 2;
        }
        else
        {
            // Indexed custom packet: id <= -2, index = id * -1 - 2.
            index = id * -1 - 2;
            if (!_customPacketTypeByIndex.TryGetValue(index, out handlerID)) return false;
            wireId = id;
        }
        if (handlerID is null) return false;

        _customPackets.TryGetValue(wireId, out long count);
        _customPackets[wireId] = count + 1;

        try
        {
            if (Features.TryHandle(conn, handlerID, p)) return true;
        }
        catch (ProtocolException ex)
        {
            Log.Warn($"Malformed feature packet {Logger.Clean(handlerID)} from client {conn.Id}: {ex.Message}");
        }

        RelayCustomPacket(conn, wireId, p.PeekRemaining().ToArray());
        return true;
    }

    private void RelayCustomPacket(ClientConnection from, int wireId, byte[] body)
    {
        if (from.Player == null) return;
        var room = Rooms.In(from.Player.Scene, from.Player.Instance);
        byte[] framed = Packet.Create(wireId).WriteRaw(body).ToFramed();
        foreach (int other in room)
        {
            if (other == from.Id) continue;
            var target = GetConnection(other);
            if (target == null) continue;
            target.SendTcp(framed);
        }
    }

    /// <summary>
    /// Registers (idempotently) a custom packet type requested by a client. Returns the assigned
    /// wire index and whether this was a fresh registration that must be advertised to all clients.
    /// </summary>
    internal bool RegisterCustomPacketType(string handlerID, out int index, out bool newlyRegistered)
    {
        index = -1;
        newlyRegistered = false;
        if (string.IsNullOrEmpty(handlerID) || handlerID.Length > 256) return false;
        if (_customPacketTypes.TryGetValue(handlerID, out index))
        {
            newlyRegistered = false;
            return true;
        }
        if (_customPacketTypes.Count >= 64) return false;
        index = _nextCustomPacketIndex++;
        _customPacketTypes[handlerID] = index;
        _customPacketTypeByIndex[index] = handlerID;
        newlyRegistered = true;
        return true;
    }

    internal void RelayPlayerDamage(ClientConnection from, int targetId, ReadOnlySpan<byte> body)
    {
        var target = GetConnection(targetId);
        if (target?.Player is not { } targetPlayer ||
            targetPlayer.Scene != from.Player!.Scene || targetPlayer.Instance != from.Player.Instance)
        {
            Log.Debug($"Ignoring playerDamage from client {from.Id} to unavailable/out-of-room player {targetId}.");
            return;
        }
        ServerSend.PlayerDamage(target, body);
    }

    internal void RelayBreakableGlassDamage(ClientConnection from, int trackedId, ReadOnlySpan<byte> body)
    {
        var entry = Objects.Get(trackedId);
        var target = entry == null ? null : GetConnection(entry.Controller);
        if (entry == null || entry.Scene != from.Player!.Scene || entry.Instance != from.Player.Instance ||
            target?.Player is not { } targetPlayer ||
            targetPlayer.Scene != entry.Scene || targetPlayer.Instance != entry.Instance)
        {
            Log.Debug($"Ignoring breakableGlassDamage from client {from.Id} for unavailable/out-of-room object {trackedId}.");
            return;
        }
        ServerSend.BreakableGlassDamage(target, trackedId, body);
    }

    internal void RelayObjectControllerPacket(ClientConnection from, ClientPackets packet, Packet p)
    {
        int trackedId = p.ReadInt();
        var entry = Objects.Get(trackedId);
        var target = entry == null ? null : GetConnection(entry.Controller);
        if (entry == null || entry.Scene != from.Player!.Scene || entry.Instance != from.Player.Instance ||
            target?.Player is not { } targetPlayer ||
            targetPlayer.Scene != entry.Scene || targetPlayer.Instance != entry.Instance)
        {
            Log.Debug($"Ignoring {packet} from client {from.Id} for unavailable/out-of-room object {trackedId}.");
            return;
        }

        if (!_passMap.TryGetValue((int)packet, out int serverPacketId))
            throw new InvalidOperationException($"No server packet mapping exists for controller-routed packet {packet}.");
        ServerSend.ObjectControllerPacket(target, serverPacketId, trackedId, p.PeekRemaining());
        _controllerRouted.TryGetValue((int)packet, out long count);
        _controllerRouted[(int)packet] = count + 1;
    }

    internal void RelayTrackedRoomPacket(
        ClientConnection from,
        ClientPackets packet,
        int trackedId,
        ReadOnlySpan<byte> fields)
    {
        if (from.Player is not { } player) return;
        var entry = Objects.Get(trackedId);
        if (entry == null || entry.Controller != player.Id ||
            entry.Scene != player.Scene || entry.Instance != player.Instance)
        {
            Log.Debug($"Ignoring {packet} from client {from.Id} for an unavailable, out-of-room, or non-owned object {trackedId}.");
            return;
        }
        if (!_passMap.TryGetValue((int)packet, out int serverPacketId))
            throw new InvalidOperationException($"No server packet mapping exists for tracked-room packet {packet}.");

        byte[] framed = Packet.Create(serverPacketId).WriteRaw(fields).ToFramed();
        foreach (int otherId in Rooms.In(player.Scene, player.Instance))
        {
            if (otherId != player.Id)
                GetConnection(otherId)?.SendTcp(framed);
        }
        _trackedRoomRouted.TryGetValue((int)packet, out long count);
        _trackedRoomRouted[(int)packet] = count + 1;
    }

    internal void RelayTrackedRoomPacketForObjects(
        ClientConnection from,
        ClientPackets packet,
        int trackedId,
        int relatedTrackedId,
        ReadOnlySpan<byte> fields)
    {
        if (from.Player is not { } player) return;
        var relatedEntry = Objects.Get(relatedTrackedId);
        if (relatedEntry == null || relatedEntry.Controller != player.Id ||
            relatedEntry.Scene != player.Scene || relatedEntry.Instance != player.Instance)
        {
            Log.Debug($"Ignoring {packet} from client {from.Id} for unavailable, out-of-room, or non-owned related object {relatedTrackedId}.");
            return;
        }

        RelayTrackedRoomPacket(from, packet, trackedId, fields);
    }

    internal void RequestObjectSync(ClientConnection destination)
    {
        if (destination.Player == null) return;
        ClearObjectSync(destination.Id);
        var sources = Rooms.In(destination.Player.Scene, destination.Player.Instance)
            .Where(id => id != destination.Id)
            .ToArray();

        if (sources.Length == 0)
        {
            Log.Info($"Object sync client={destination.Id} room={Logger.Clean(destination.Player.Scene)}/{destination.Player.Instance}: no peers; sending cached objects.");
            SendRelevantObjects(destination, null);
            return;
        }

        var waiting = _loadingClientsWaitingFrom.ContainsKey(destination.Id)
            ? _loadingClientsWaitingFrom[destination.Id]
            : (_loadingClientsWaitingFrom[destination.Id] = new List<int>());
        waiting.Clear();

        foreach (int source in sources)
        {
            waiting.Add(source);
            if (!_clientsWaitingUpDate.TryGetValue(source, out var destinations))
                _clientsWaitingUpDate[source] = destinations = new List<int>();
            if (!destinations.Contains(destination.Id))
                destinations.Add(destination.Id);

            var sourceConnection = GetConnection(source);
            if (sourceConnection != null)
            {
                byte[] framed = Packet.Create(ServerPackets.updateRequest)
                    .Write(false).Write(destination.Id).ToFramed();
                sourceConnection.SendTcp(framed);
                Log.Info($"Object sync requested source={source} destination={destination.Id} instantiate=false.");
            }
            else
            {
                waiting.Remove(source);
            }
        }

        if (waiting.Count == 0)
        {
            _loadingClientsWaitingFrom.Remove(destination.Id);
            SendRelevantObjects(destination, null);
        }
    }

    private IEnumerable<int> GetWaitingClients(int source)
    {
        if (_clientsWaitingUpDate.TryGetValue(source, out var destinations))
            return destinations.ToArray();
        return Array.Empty<int>();
    }

    private void SendRelevantObjects(ClientConnection destination, int? fromController)
    {
        if (destination.Player == null) return;
        int sent = 0;
        foreach (var entry in Objects.Entries)
        {
            if (entry.Scene != destination.Player.Scene || entry.Instance != destination.Player.Instance)
                continue;
            if (fromController.HasValue && entry.Controller != fromController.Value)
                continue;
            byte[] framed = Packet.Create(ServerPackets.trackedObject)
                .WriteRaw(entry.LastPacket).ToFramed();
            destination.SendTcp(framed);
            sent++;
        }
        Log.Info($"Object sync replay destination={destination.Id} count={sent} controller={(fromController?.ToString() ?? "any")}.");
    }

    private void DoneSendingUpToDateObjects(int source, int forClient)
    {
        if (!_clientsWaitingUpDate.TryGetValue(source, out var destinations) ||
            !destinations.Remove(forClient))
        {
            Log.Debug($"Ignoring unsolicited object sync completion source={source} destination={forClient}.");
            return;
        }

        Log.Info($"Object sync complete source={source} destination={forClient}.");
        if (destinations.Count == 0)
            _clientsWaitingUpDate.Remove(source);

        if (_loadingClientsWaitingFrom.TryGetValue(forClient, out var sources))
        {
            sources.Remove(source);
            if (sources.Count == 0)
            {
                _loadingClientsWaitingFrom.Remove(forClient);
                if (GetConnection(forClient) is { } destination)
                    SendRelevantObjects(destination, null);
            }
        }
    }

    private void ClearObjectSync(int clientId)
    {
        if (_loadingClientsWaitingFrom.Remove(clientId, out var sources))
        {
            foreach (int source in sources)
                RemoveObjectSyncWaiter(source, clientId);
        }

        if (_clientsWaitingUpDate.Remove(clientId, out var destinations))
        {
            foreach (int destinationId in destinations)
            {
                if (!_loadingClientsWaitingFrom.TryGetValue(destinationId, out var pending) ||
                    !pending.Remove(clientId) || pending.Count != 0)
                    continue;

                _loadingClientsWaitingFrom.Remove(destinationId);
                if (GetConnection(destinationId) is { } destination)
                    SendRelevantObjects(destination, null);
            }
        }
    }

    private void RemoveObjectSyncWaiter(int source, int destination)
    {
        if (!_clientsWaitingUpDate.TryGetValue(source, out var destinations)) return;
        destinations.Remove(destination);
        if (destinations.Count == 0)
            _clientsWaitingUpDate.Remove(source);
    }

    private void DoneLoadingScene(int destination)
    {
        Log.Info($"Client {destination} reported scene load complete.");
        if (_loadingClientsWaitingFrom.TryGetValue(destination, out var sources))
        {
            bool stillWaiting = sources.Any(source =>
                _clientsWaitingUpDate.TryGetValue(source, out var waiting) &&
                waiting.Contains(destination));
            if (stillWaiting)
            {
                Log.Debug($"Client {destination} finished scene loading before peer object sync completed.");
                return;
            }

            if (GetConnection(destination) is { } destinationConnection)
                SendRelevantObjects(destinationConnection, null);
            _loadingClientsWaitingFrom.Remove(destination);
        }
    }

    internal void HandleRegistryPacket(ClientConnection conn, ClientPackets packet, Packet p)
    {
        if (conn.Player == null) return;
        byte[] body = p.PeekRemaining().ToArray();

        if (packet == ClientPackets.trackedObject)
        {
            HandleTrackedObject(conn, body);
            return;
        }

        if (packet == ClientPackets.giveObjectControl)
        {
            HandleGiveObjectControl(conn, body);
            return;
        }

        if (packet == ClientPackets.destroyObject)
        {
            var destroy = Packet.Parse(body);
            int trackedId = destroy.ReadInt();
            bool removeFromList = destroy.ReadBool();
            if (destroy.UnreadLength != 0) throw new ProtocolException("trailing bytes in destroyObject.");
            if (!OwnsObject(conn, trackedId, packet)) return;
            Objects.Remove(trackedId);
            Log.Debug($"Object registry destroy id={trackedId} controller={conn.Id}.");
            ServerSend.DestroyObject(this, trackedId, removeFromList, conn.Id);
            return;
        }
        else if (packet == ClientPackets.updateObjectRequest)
        {
            if (body.Length < 5) throw new ProtocolException("truncated updateObjectRequest.");
            Packet full = Packet.Parse(body);
            _ = full.ReadBool();
            int trackedId = full.ReadInt();
            string typeId = full.ReadString();
            _ = full.ReadInt();
            int controller = full.ReadInt();
            _ = full.ReadInt();
            _ = full.ReadInt();
            string scene = full.ReadString();
            int instance = full.ReadInt();
            if (controller != conn.Id || !OwnsObject(conn, trackedId, packet)) return;

            var entry = Objects.Get(trackedId)!;
            if (entry.Scene != scene || entry.Instance != instance)
            {
                Log.Debug($"Ignoring object sync snapshot outside registered room id={trackedId} source={conn.Id}.");
                return;
            }

            byte[] fullObject = body.AsSpan(1).ToArray();
            if (!RecordLaserState(fullObject, conn.Id)) return;
            if (!Objects.CanStore(trackedId, fullObject.Length, Config.MaxTrackedObjects, Config.MaxObjectCacheBytes))
            {
                Log.Debug($"Ignoring object sync snapshot that exceeds cache limits id={trackedId} source={conn.Id}.");
                return;
            }
            Objects.Update(trackedId, conn.Id, scene, instance,
                           (int)ServerPackets.trackedObject, fullObject);
            Log.Debug($"Object registry update id={trackedId} controller={controller} scene={Logger.Clean(scene)}/{instance} source={conn.Id} type={Logger.Clean(typeId)}.");
            foreach (int waitingClient in GetWaitingClients(conn.Id).ToArray())
            {
                if (GetConnection(waitingClient) is { } destination)
                {
                    byte[] framed = Packet.Create(ServerPackets.trackedObject)
                        .WriteRaw(fullObject).ToFramed();
                    destination.SendTcp(framed);
                }
            }
        }
        else if (packet != ClientPackets.DoneLoadingScene &&
                 packet != ClientPackets.DoneSendingUpdaToDateObjects &&
                 packet != ClientPackets.IDConfirm)
        {
            int idOffset = packet is ClientPackets.trackedObjects or ClientPackets.objectUpdate ? 1 : 0;
            if (body.Length < idOffset + sizeof(int))
                throw new ProtocolException($"truncated {packet}.");

            int trackedId = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(idOffset));
            if (!OwnsObject(conn, trackedId, packet)) return;
            if (!RecordLaserState(body, conn.Id)) return;

        }

        if (packet == ClientPackets.updateObjectRequest)
        {
            return;
        }

        if (packet == ClientPackets.DoneSendingUpdaToDateObjects)
        {
            int forClient = body.Length >= 4 ? BinaryPrimitives.ReadInt32LittleEndian(body) : 0;
            DoneSendingUpToDateObjects(conn.Id, forClient);
            return;
        }

        if (packet == ClientPackets.DoneLoadingScene)
        {
            DoneLoadingScene(conn.Id);
            return;
        }

        TryPassthrough(conn, (int)packet, p);
    }

    private bool RecordLaserState(ReadOnlySpan<byte> data, int clientId)
    {
        if (!Config.LaserRelayEnabled) return true;
        for (int offset = 0; offset + 16 <= data.Length; offset++)
        {
            if (data[offset] != (byte)'H' || data[offset + 1] != (byte)'L' ||
                data[offset + 2] != (byte)'S') continue;
            Interlocked.Increment(ref _laserUpdates);
            byte version = data[offset + 3];
            int setting = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 4));
            int color = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 8));
            int zero = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + 12));
            if (version != 1 || setting < 0 || color < 0 || zero < 0)
            {
                Interlocked.Increment(ref _laserInvalidStates);
                Log.Warn($"Rejected invalid laser state in tracked update client={clientId} version={version}.");
                return false;
            }
            return true;
        }
        return true;
    }

    private void HandleGiveObjectControl(ClientConnection conn, byte[] body)
    {
        var packet = Packet.Parse(body);
        int trackedId = packet.ReadInt();
        int requestedController = packet.ReadInt();
        int debounceCount = packet.ReadInt();
        if (debounceCount < 0 || debounceCount > Config.MaxClientCount)
            throw new ProtocolException($"invalid giveObjectControl debounce count {debounceCount}.");
        var debounce = new HashSet<int>();
        for (int i = 0; i < debounceCount; i++)
            debounce.Add(packet.ReadInt());
        if (packet.UnreadLength != 0)
            throw new ProtocolException("trailing bytes in giveObjectControl.");
        if (!OwnsObject(conn, trackedId, ClientPackets.giveObjectControl)) return;

        var entry = Objects.Get(trackedId)!;
        int controller = requestedController;
        if (controller == -1)
        {
            controller = Rooms.In(entry.Scene, entry.Instance)
                .Where(id => id != conn.Id && !debounce.Contains(id))
                .OrderBy(id => id)
                .FirstOrDefault();
            if (controller == 0)
            {
                Objects.Remove(trackedId);
                ServerSend.DestroyObject(this, trackedId, removeFromList: true);
                Log.Info($"Destroyed object {trackedId}; no client could take control.");
                return;
            }
        }

        var target = GetConnection(controller);
        if (controller <= 0 || target?.Player is not { } player ||
            player.Scene != entry.Scene || player.Instance != entry.Instance)
        {
            Log.Debug($"Ignoring invalid object controller transfer id={trackedId} target={controller}.");
            return;
        }

        Objects.UpdateController(trackedId, controller);
        ServerSend.GiveObjectControl(this, trackedId, controller, debounce);
    }

    private void HandleTrackedObject(ClientConnection conn, byte[] body)
    {
        var packet = Packet.Parse(body);
        packet.ReadInt(); // Client-local tracked ID is replaced with the server ID.
        string typeId = packet.ReadString();
        int initTracker = packet.ReadInt();
        int controller = packet.ReadInt();
        int parent = packet.ReadInt();
        int localTrackedIdOffset = body.Length - packet.UnreadLength;
        packet.ReadInt();
        string scene = packet.ReadString();
        int instance = packet.ReadInt();
        packet.ReadBool(); // sceneInit
        packet.ReadUInt(); // localWaitingIndex
        packet.ReadBool(); // active

        if (controller != conn.Id || scene != conn.Player!.Scene || instance != conn.Player.Instance)
        {
            Log.Debug($"Ignoring tracked object registration with invalid owner/room source={conn.Id} controller={controller} scene={Logger.Clean(scene)}/{instance}.");
            return;
        }

        if (!Objects.CanStore(-1, body.Length, Config.MaxTrackedObjects, Config.MaxObjectCacheBytes))
        {
            Log.Debug($"Rejecting tracked object registration because the cache limit is reached (client={conn.Id}, entries={Objects.Count}, bytes={Objects.CachedBytes}).");
            return;
        }

        int trackedId = Objects.AllocateTrackedId();
        byte[] responseBody = (byte[])body.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(responseBody, trackedId);

        // The creator needs its local index in the first response to resolve its pending object.
        // Future replays must not carry that client-specific index.
        byte[] cachedBody = (byte[])responseBody.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(cachedBody.AsSpan(localTrackedIdOffset), -1);
        Objects.Update(trackedId, controller, scene, instance,
                       (int)ServerPackets.trackedObject, cachedBody);
        ServerSend.TrackedObject(this, conn.Id, scene, instance, responseBody);
        Log.Debug($"Registered tracked object id={trackedId} controller={controller} source={conn.Id} " +
                  $"scene={Logger.Clean(scene)}/{instance} type={Logger.Clean(typeId)} initTracker={initTracker} parent={parent}.");
    }

    private bool OwnsObject(ClientConnection conn, int trackedId, ClientPackets packet)
    {
        var entry = Objects.Get(trackedId);
        if (entry?.Controller == conn.Id) return true;
        Log.Debug($"Ignoring {packet} from client {conn.Id} for object {trackedId} not controlled by that client.");
        return false;
    }

    private void NoteUnhandled(ClientConnection conn, int id)
    {
        _unhandled.TryGetValue(id, out long n);
        _unhandled[id] = n + 1;
        if (n == 0)
        {
            string name = Enum.IsDefined(typeof(ClientPackets), id) ? ((ClientPackets)id).ToString() : "unknown";
            Log.Info($"Unhandled client packet {id} ({name}) from client {conn.Id}: not implemented in this build. " +
                     "Further occurrences are counted silently.");
        }
    }

    public IReadOnlyDictionary<int, long> UnhandledCounts => _unhandled;
    public IReadOnlyDictionary<int, long> PassthroughCounts => _passthrough;
    public IReadOnlyDictionary<int, long> ControllerRoutedCounts => _controllerRouted;
    public IReadOnlyDictionary<int, long> TrackedRoomRoutedCounts => _trackedRoomRouted;
    public IReadOnlyDictionary<int, long> CustomPacketCounts => _customPackets;
    /// <summary>Negotiated custom packet types (handler ID -> wire index), ordered by index.</summary>
    public IReadOnlyDictionary<string, int> RegisteredCustomPacketTypes =>
        _customPacketTypes.OrderBy(kvp => kvp.Value).ToDictionary(kvp => kvp.Key, kvp => kvp.Value);

    private void ReleaseObjectsForClient(int clientId, string scene, int instance)
    {
        int newController = Rooms.In(scene, instance)
            .Where(id => id != clientId && GetConnection(id)?.Player != null)
            .OrderBy(id => id)
            .FirstOrDefault();

        foreach (var entry in Objects.Entries
                     .Where(item => item.Controller == clientId && item.Scene == scene && item.Instance == instance)
                     .ToArray())
        {
            if (newController > 0)
            {
                Objects.UpdateController(entry.TrackedId, newController);
                ServerSend.GiveObjectControl(this, entry.TrackedId, newController, Array.Empty<int>());
                Log.Info($"Transferred object {entry.TrackedId} control from client {clientId} to {newController}.");
            }
            else
            {
                Objects.Remove(entry.TrackedId);
                ServerSend.DestroyObject(this, entry.TrackedId, removeFromList: true);
                Log.Info($"Destroyed object {entry.TrackedId}; client {clientId} left with no peer to take control.");
            }
        }
    }

    private void Tick()
    {
        long now = NowMs;
        long handshakeMs = Config.HandshakeTimeoutSeconds * 1000L;
        if (now - _lastSweepMs >= 60_000) { _lastSweepMs = now; SweepConnectTracking(now); }
        for (int id = 1; id < _slots.Length; id++)
        {
            var conn = _slots[id];
            if (conn == null) continue;
            if (conn.Player == null && now - conn.ConnectedAtMs > handshakeMs)
            {
                Disconnect(conn, "handshake timeout");
                continue;
            }
            FlushUdp(conn);
        }
    }

    // ------------------------------------------------------------------ UDP queue / batching

    /// <summary>
    /// Queue a framed packet for the next tick's UDP batch. A non-null key coalesces: a newer packet
    /// with the same key replaces the queued one (right for "latest state wins" data like player poses).
    /// </summary>
    internal void QueueUdp(ClientConnection c, byte[] framed, string? key = null)
    {
        if (c.Closed || c.UdpEndPoint == null) return;
        if (framed.Length >= 8)
        {
            int packetId = BinaryPrimitives.ReadInt32LittleEndian(framed.AsSpan(4));
            string packetName = Enum.IsDefined(typeof(ServerPackets), packetId)
                ? ((ServerPackets)packetId).ToString()
                : "unknown";
            Log.Packet("out", packetId, packetName, c.Id, "UDP", framed.Length - 4,
                       framed.AsSpan(4), Config.LogPacketPayloads);
        }
        var q = c.UdpQueue;
        if (key != null)
        {
            for (int i = 0; i < q.Count; i++)
                if (q[i].Key == key) { q[i] = new QueuedUdp(key, framed); return; }
        }
        if (q.Count >= 4096)
        {
            Interlocked.Increment(ref _udpSendQueueDrops);
            return;   // pathological backlog; UDP is lossy by design
        }
        q.Add(new QueuedUdp(key, framed));
    }

    private void FlushUdp(ClientConnection c)
    {
        var q = c.UdpQueue;
        if (q.Count == 0) return;
        if (c.UdpEndPoint == null || _udp == null) { q.Clear(); return; }

        // Server -> client UDP datagram: [int32 len][int32 batchedPacket][ ([int32 len][payload])... ],
        // wrapped in an authenticated encrypted record when the connection negotiated secure UDP.
        int i = 0;
        while (i < q.Count)
        {
            int total = 4;                       // the batchedPacket id
            int j = i;
            while (j < q.Count)
            {
                int size = q[j].Framed.Length;
                int securityOverhead = c.UdpCrypto == null ? 0 : UdpSessionCrypto.MaxOverhead;
                if (4 + total + size + securityOverhead > UdpMtu) break;
                total += size;
                j++;
            }
            if (j == i)
            {
                Interlocked.Increment(ref _udpSendQueueDrops);
                i++;
                continue;
            }

            var datagram = new byte[4 + total];
            BinaryPrimitives.WriteInt32LittleEndian(datagram, total);
            BinaryPrimitives.WriteInt32LittleEndian(datagram.AsSpan(4), (int)ServerPackets.batchedPacket);
            int off = 8;
            for (int k = i; k < j; k++)
            {
                q[k].Framed.CopyTo(datagram, off);
                off += q[k].Framed.Length;
            }

            byte[] outgoing = c.UdpCrypto == null
                ? datagram
                : c.UdpCrypto.EncryptServerDatagram(c.Id, datagram);
            try { _udp.Send(outgoing, outgoing.Length, c.UdpEndPoint); }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                Log.Debug($"UDP send to client {c.Id} failed: {ex.Message}");
            }
            i = j;
        }
        q.Clear();
    }

    // ------------------------------------------------------------------ players

    internal IEnumerable<ClientConnection> Registered()
    {
        for (int id = 1; id < _slots.Length; id++)
        {
            var c = _slots[id];
            if (c != null && c.Player != null && !c.Closed) yield return c;
        }
    }

    /// <summary>Every open connection, including ones that have not finished the welcome handshake.</summary>
    internal IEnumerable<ClientConnection> Connections()
    {
        for (int id = 1; id < _slots.Length; id++)
            if (_slots[id] is { Closed: false } c) yield return c;
    }

    /// <summary>Disconnect every open connection from <paramref name="ip"/>. Returns how many.</summary>
    internal int DisconnectAddress(IPAddress ip, string reason)
    {
        int n = 0;
        foreach (var c in Connections().ToList())
            if (c.RemoteAddress.Equals(ip)) { Disconnect(c, reason); n++; }
        return n;
    }

    internal ClientConnection? GetConnection(int id)
        => id > 0 && id < _slots.Length && _slots[id] is { Closed: false } c ? c : null;

    internal void RegisterPlayer(ClientConnection c, string username, string scene, int instance, int iff, int color)
    {
        var player = new PlayerInfo { Id = c.Id, Username = username, IFF = iff, ColorIndex = color, Scene = scene, Instance = instance };
        var others = Registered().Where(o => o != c).ToList();

        // Same order as upstream ServerClient.SendIntoGame:
        // 1. tell the newcomer about everyone already here (inControl = nobody else in this scene)
        bool inControl = true;
        foreach (var o in others)
        {
            ServerSend.SpawnPlayer(c, o.Player!, join: false);
            inControl &= o.Player!.Scene != scene;
        }
        // 2. register, then tell everyone else about the newcomer
        c.Player = player;
        Rooms.Add(scene, instance, c.Id);
        BumpInstance(instance, +1);
        foreach (var entry in Objects.Entries)
        {
            if (entry.Scene == scene && entry.Instance == instance)
            {
                byte[] framed = Packet.Create(entry.PacketId).WriteRaw(entry.LastPacket).ToFramed();
                c.SendTcp(framed);
            }
        }
        foreach (var o in others) ServerSend.SpawnPlayer(o, player, join: true);
        PublishIndexPlayerCount();
        // 3. ask existing controllers for up-to-date objects, let the client sync, then signal completion
        RequestObjectSync(c);
        ServerSend.ConnectSync(c, inControl);
        ServerSend.ConnectionComplete(c);
        if (_tnhSessions.Count > 0)
            ServerSend.InitTNHInstances(this, c);
        foreach (int standaloneInstance in _standaloneInstances)
            ServerSend.AddInstance(c, standaloneInstance);

        Log.Info($"Player {c.Id} \"{Logger.Clean(username)}\" from {c.RemoteAddress} joined scene \"{Logger.Clean(scene)}\" " +
                 $"instance {instance}. {PlayerCount}/{Config.MaxClientCount} online.");
    }

    internal void MovePlayer(PlayerInfo p, string scene, int instance)
    {
        string oldScene = p.Scene;
        int oldInstance = p.Instance;
        Rooms.Remove(p.Scene, p.Instance, p.Id);
        Features.RemovePlayer(p.Id);
        ReleaseObjectsForClient(p.Id, p.Scene, p.Instance);
        if (p.Instance != instance)
        {
            BumpInstance(p.Instance, -1);
            BumpInstance(instance, +1);
        }
        p.Scene = scene;
        p.Instance = instance;
        Rooms.Add(scene, instance, p.Id);
        Log.Info($"Player {p.Id} room changed {Logger.Clean(oldScene)}/{oldInstance} -> {Logger.Clean(scene)}/{instance}.");
    }

    private void BumpInstance(int instance, int delta)
    {
        _activeInstances.TryGetValue(instance, out int n);
        n += delta;
        if (n <= 0) _activeInstances.Remove(instance); else _activeInstances[instance] = n;
    }

    internal void Disconnect(ClientConnection conn, string reason)
    {
        if (conn.Closed) return;
        var p = conn.Player;
        if (p == null)
        {
            conn.Close();
            if (_slots[conn.Id] == conn) _slots[conn.Id] = null;
            Log.Info($"Client {conn.Id} ({conn.Remote}) dropped before joining ({reason}).");
            return;
        }
        Features.RecordReconnect(conn);
        conn.Close();
        if (_slots[conn.Id] == conn) _slots[conn.Id] = null;
        ClearObjectSync(conn.Id);
        conn.Player = null;
        Rooms.Remove(p.Scene, p.Instance, p.Id);
        ReleaseObjectsForClient(p.Id, p.Scene, p.Instance);
        RemoveFromTNHSessions(p.Id, conn.ConnectionIdentity);
        RemoveSpectatorHost(p.Id);
        BumpInstance(p.Instance, -1);
        Log.Info($"Player {p.Id} \"{Logger.Clean(p.Username)}\" left ({reason}). {PlayerCount} online.");
        ServerSend.ClientDisconnect(this, p.Id);
        PublishIndexPlayerCount();
    }

    internal TNHSession CreateTNHSession(int instance, int hostId, Guid hostConnectionIdentity)
    {
        if (!_tnhSessions.TryGetValue(instance, out var session))
        {
            session = new TNHSession(instance);
            _tnhSessions.Add(instance, session);
        }
        session.HostId = hostId;
        session.HostConnectionIdentity = hostConnectionIdentity;
        session.PlayerIds.Add(hostId);
        return session;
    }

    internal TNHSession AllocateTNHSession(int hostId, Guid hostConnectionIdentity)
    {
        return CreateTNHSession(AllocateInstanceId(), hostId, hostConnectionIdentity);
    }

    internal int AllocateStandaloneInstance()
    {
        int instance = AllocateInstanceId();
        _standaloneInstances.Add(instance);
        return instance;
    }

    private int AllocateInstanceId()
    {
        int candidate = _nextInstance;
        do
        {
            if (!_activeInstances.ContainsKey(candidate) &&
                !_standaloneInstances.Contains(candidate) &&
                !_tnhSessions.ContainsKey(candidate))
            {
                _nextInstance = candidate == int.MaxValue ? 1 : candidate + 1;
                return candidate;
            }

            candidate = candidate == int.MaxValue ? 1 : candidate + 1;
        } while (candidate != _nextInstance);

        throw new InvalidOperationException("No available positive instance IDs.");
    }

    internal bool TryGetTNHSession(int instance, out TNHSession session)
        => _tnhSessions.TryGetValue(instance, out session!);

    internal IEnumerable<int> GetTNHPlayers(int instance)
    {
        if (_tnhSessions.TryGetValue(instance, out var session))
            return session.CurrentlyPlaying.ToArray();
        return Array.Empty<int>();
    }

    internal void SetSpectatorHost(int clientId, bool enabled)
    {
        if (enabled)
        {
            _spectatorHosts.Add(clientId);
            if (!_spectatorHostControllers.ContainsKey(clientId))
                _availableSpectatorHosts.Add(clientId);
        }
        else
        {
            RemoveSpectatorHost(clientId);
        }
    }

    internal int RequestSpectatorHost(int controllerId)
    {
        int host = _availableSpectatorHosts.OrderBy(id => id).FirstOrDefault(-1);
        if (host < 0) return -1;
        _availableSpectatorHosts.Remove(host);
        _spectatorHostByController[controllerId] = host;
        _spectatorHostControllers[host] = controllerId;
        return host;
    }

    internal bool TryGetSpectatorHostController(int host, out int controller)
        => _spectatorHostControllers.TryGetValue(host, out controller);

    internal bool TryGetSpectatorControllerHost(int controller, out int host)
        => _spectatorHostByController.TryGetValue(controller, out host);

    internal bool UnassignSpectatorHost(int controllerId)
    {
        if (!_spectatorHostByController.TryGetValue(controllerId, out int host))
            return false;
        _spectatorHostByController.Remove(controllerId);
        _spectatorHostControllers.Remove(host);
        if (_spectatorHosts.Contains(host))
            _availableSpectatorHosts.Add(host);
        ServerSend.UnassignSpectatorHost(this, host);
        return true;
    }

    internal int ReassignSpectatorHost(int controllerId, IReadOnlyCollection<int> debounce)
    {
        if (_spectatorHostByController.TryGetValue(controllerId, out int oldHost))
        {
            _spectatorHostByController.Remove(controllerId);
            _spectatorHostControllers.Remove(oldHost);
            if (_spectatorHosts.Contains(oldHost) && !debounce.Contains(oldHost))
                _availableSpectatorHosts.Add(oldHost);
        }
        int host = _availableSpectatorHosts
            .Where(id => !debounce.Contains(id))
            .OrderBy(id => id)
            .FirstOrDefault(-1);
        if (host < 0) return -1;
        _availableSpectatorHosts.Remove(host);
        _spectatorHostByController[controllerId] = host;
        _spectatorHostControllers[host] = controllerId;
        return host;
    }

    private void RemoveSpectatorHost(int clientId)
    {
        _spectatorHosts.Remove(clientId);
        _availableSpectatorHosts.Remove(clientId);
        if (_spectatorHostControllers.TryGetValue(clientId, out int controller))
        {
            _spectatorHostControllers.Remove(clientId);
            _spectatorHostByController.Remove(controller);
            ServerSend.GiveUpSpectatorHost(this, controller);
        }
        if (_spectatorHostByController.TryGetValue(clientId, out int host))
        {
            _spectatorHostByController.Remove(clientId);
            _spectatorHostControllers.Remove(host);
            if (_spectatorHosts.Contains(host))
                _availableSpectatorHosts.Add(host);
        }
    }

    internal bool AddTNHPlayer(int instance, int playerId)
    {
        if (!_tnhSessions.TryGetValue(instance, out var session)) return false;
        session.PlayerIds.Add(playerId);
        if (!session.CurrentlyPlaying.Add(playerId)) return true;
        session.Played.Add(playerId);
        if (session.CurrentlyPlaying.Count == 1)
        {
            session.Controller = session.HostId == playerId
                ? playerId
                : session.CurrentlyPlaying.Min();
            ServerSend.SetTNHController(this, instance, session.Controller);
        }
        return true;
    }

    internal bool RemoveTNHPlayer(int instance, int playerId)
    {
        if (!_tnhSessions.TryGetValue(instance, out var session)) return false;
        session.PlayerIds.Remove(playerId);
        session.CurrentlyPlaying.Remove(playerId);
        session.Dead.Remove(playerId);
        if (session.Initializer == playerId)
        {
            session.Initializer = -1;
            session.InitializationRequested = false;
        }
        if (session.CurrentlyPlaying.Count == 0)
        {
            session.ResetRun();
        }
        else if (session.Controller == playerId)
        {
            int newController = session.CurrentlyPlaying.Contains(session.HostId)
                ? session.HostId
                : session.CurrentlyPlaying.Min();
            session.Controller = newController;
            ServerSend.SetTNHController(this, instance, newController);
        }
        return true;
    }

    private void RemoveFromTNHSessions(int playerId, Guid connectionIdentity)
    {
        foreach (int instance in _tnhSessions.Keys.ToArray())
        {
            if (_tnhSessions.TryGetValue(instance, out var session) &&
                session.HostConnectionIdentity == connectionIdentity)
            {
                session.HostId = -1;
                session.HostConnectionIdentity = null;
                session.ResetRun();
            }
            RemoveTNHPlayer(instance, playerId);
        }
    }

    internal void OnIndexServerListed(IndexServerClient client, int generation, int entryId)
    {
        if (_indexServerClient != client || !client.IsGenerationActive(generation)) return;
        _indexServerGeneration = generation;
        _indexServerListed = true;
        Log.Info($"Listed on the H3MP index server as entry {entryId}.");
        client.SendPlayerCount(generation, PlayerCount);
    }

    internal void OnIndexServerUnlisted(IndexServerClient client, int generation)
    {
        if (_indexServerClient != client || generation != _indexServerGeneration) return;
        _indexServerListed = false;
        Log.Warn("The H3MP index server removed this server listing.");
    }

    internal void OnIndexServerDisconnected(IndexServerClient client, int generation)
    {
        if (_indexServerClient != client || generation != _indexServerGeneration) return;
        _indexServerListed = false;
        _indexServerGeneration = 0;
        if (_cts.IsCancellationRequested)
            Log.Info("H3MP index-server registration stopped.");
        else
            Log.Warn("Disconnected from the H3MP index server; registration will be retried.");
    }

    internal void OnIndexServerConfirmConnection(IndexServerClient client, int generation, int forClient)
    {
        if (_indexServerClient != client || !_indexServerListed ||
            generation != _indexServerGeneration || !client.IsGenerationActive(generation))
            return;

        bool valid = Connections().Count() < Config.MaxClientCount;
        client.SendConfirmConnection(generation, valid, forClient);
    }

    private void PublishIndexPlayerCount()
    {
        if (_indexServerListed)
            _indexServerClient?.SendPlayerCount(_indexServerGeneration, PlayerCount);
    }
}
