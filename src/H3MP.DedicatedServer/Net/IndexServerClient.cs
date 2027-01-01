using System.Buffers.Binary;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Channels;
using H3MP.DedicatedServer.Protocol;

namespace H3MP.DedicatedServer.Net;

internal sealed class IndexServerClient
{
    private const int MaxFrameBytes = 1024 * 1024;

    private enum ClientPacket
    {
        WelcomeReceived = 0,
        Ping = 1,
        List = 3,
        Unlist = 4,
        PlayerCount = 7,
        ConfirmConnection = 8,
    }

    private enum ServerPacket
    {
        Welcome = 0,
        Ping = 1,
        Listed = 3,
        ConfirmConnection = 5,
        Unlisted = 8,
    }

    private readonly GameServer _server;
    private readonly Logger _log;
    private readonly ServerConfig _config;
    private int _nextGeneration;
    private int _activeGeneration;
    private IndexSession? _session;

    public IndexServerClient(GameServer server, Logger log, ServerConfig config)
    {
        _server = server;
        _log = log;
        _config = config;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        int retrySeconds = 1;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(_config.IndexServerAddress, _config.IndexServerPort, cancellationToken)
                    .ConfigureAwait(false);
                tcp.NoDelay = true;
                Stream stream = tcp.GetStream();
                if (_config.IndexServerTlsEnabled)
                {
                    var tls = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
                    await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                    {
                        TargetHost = string.IsNullOrWhiteSpace(_config.IndexServerTlsName)
                            ? _config.IndexServerAddress
                            : _config.IndexServerTlsName,
                        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                        CertificateRevocationCheckMode = X509RevocationMode.Online
                    }, cancellationToken).ConfigureAwait(false);
                    stream = tls;
                    _log.Info($"Connected to H3MP index server {_config.IndexServerAddress}:{_config.IndexServerPort} over TLS.");
                }
                else
                {
                    if (!_config.IndexServerAllowPlaintext)
                        throw new InvalidOperationException("Plaintext index-server connections are disabled.");
                    _log.Warn($"Connected to H3MP index server {_config.IndexServerAddress}:{_config.IndexServerPort} using plaintext (legacy compatibility only).");
                }
                retrySeconds = 1;
                await RunSessionAsync(tcp, stream, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.Warn($"H3MP index-server connection failed: {ex.Message}");
            }

            try { await Task.Delay(TimeSpan.FromSeconds(retrySeconds), cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            retrySeconds = Math.Min(retrySeconds * 2, 30);
        }
    }

    public bool IsGenerationActive(int generation)
        => Volatile.Read(ref _activeGeneration) == generation;

    public void SendPlayerCount(int generation, int playerCount)
        => Send(generation, Packet.Create((int)ClientPacket.PlayerCount).Write(playerCount).ToFramed());

    public void SendConfirmConnection(int generation, bool valid, int forClient)
        => Send(generation, Packet.Create((int)ClientPacket.ConfirmConnection).Write(valid).Write(forClient).ToFramed());

    public void Unlist(int generation)
    {
        if (IsGenerationActive(generation))
            Send(generation, Packet.Create((int)ClientPacket.Unlist).ToFramed());
    }

    private async Task RunSessionAsync(TcpClient tcp, Stream stream, CancellationToken cancellationToken)
    {
        var session = new IndexSession(tcp);
        int generation = Interlocked.Increment(ref _nextGeneration);
        Volatile.Write(ref _activeGeneration, generation);
        Volatile.Write(ref _session, session);

        try
        {
            Packet welcome = Packet.Parse(await ReadFrameAsync(stream, cancellationToken).ConfigureAwait(false));
            if (welcome.ReadInt() != (int)ServerPacket.Welcome)
                throw new InvalidDataException("Index server did not start with a welcome packet.");
            string message = welcome.ReadString();
            _ = welcome.ReadInt();
            string minimumVersion = welcome.ReadString();
            RequireConsumed(welcome, "welcome");
            if (!Version.TryParse(ProtocolCompatibility.TargetH3mpVersion, out var current) ||
                !Version.TryParse(minimumVersion, out var minimum) || current < minimum)
                throw new InvalidDataException($"Index server requires H3MP {minimumVersion} or later; this server supports {ProtocolCompatibility.TargetH3mpVersion}.");

            _log.Info($"H3MP index server: {Logger.Clean(message)} (minimum H3MP version {minimumVersion}).");
            if (!session.TrySend(Packet.Create((int)ClientPacket.WelcomeReceived).Write(ProtocolCompatibility.TargetH3mpVersion).ToFramed()) ||
                !session.TrySend(CreateListPacket()))
                throw new IOException("Could not queue index-server registration packets.");

            await RunWireLoopAsync(session, generation, stream, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            session.Close();
            Interlocked.CompareExchange(ref _session, null, session);
            if (Interlocked.CompareExchange(ref _activeGeneration, 0, generation) == generation)
                await _server.PostAsync(() => _server.OnIndexServerDisconnected(this, generation)).ConfigureAwait(false);
        }
    }

    private async Task RunWireLoopAsync(
        IndexSession session,
        int generation,
        Stream stream,
        CancellationToken cancellationToken)
    {
        using var ioCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken ioToken = ioCancellation.Token;
        try
        {
            DateTime lastPingResponse = DateTime.UtcNow;
            Task<byte[]> readTask = ReadFrameAsync(stream, ioToken);
            Task<byte[]> writeTask = session.Outgoing.Reader.ReadAsync(ioToken).AsTask();
            Task pingTask = Task.Delay(TimeSpan.FromSeconds(15), ioToken);

            while (!ioToken.IsCancellationRequested)
            {
                Task completed = await Task.WhenAny(readTask, writeTask, pingTask).ConfigureAwait(false);
                if (completed == readTask)
                {
                    byte[] payload = await readTask.ConfigureAwait(false);
                    if (await HandlePacketAsync(session, generation, payload).ConfigureAwait(false))
                        lastPingResponse = DateTime.UtcNow;
                    readTask = ReadFrameAsync(stream, ioToken);
                }
                else if (completed == writeTask)
                {
                    byte[] frame = await writeTask.ConfigureAwait(false);
                    await stream.WriteAsync(frame, ioToken).ConfigureAwait(false);
                    writeTask = session.Outgoing.Reader.ReadAsync(ioToken).AsTask();
                }
                else
                {
                    await pingTask.ConfigureAwait(false);
                    if (DateTime.UtcNow - lastPingResponse > TimeSpan.FromSeconds(60))
                        throw new IOException("Index server ping timed out.");
                    if (!session.TrySend(Packet.Create((int)ClientPacket.Ping).Write(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).ToFramed()))
                        throw new IOException("Index-server send queue is full.");
                    pingTask = Task.Delay(TimeSpan.FromSeconds(15), ioToken);
                }
            }
        }
        finally { ioCancellation.Cancel(); }
    }

    private async Task<bool> HandlePacketAsync(IndexSession session, int generation, byte[] payload)
    {
        Packet packet = Packet.Parse(payload);
        int packetId = packet.ReadInt();
        switch (packetId)
        {
            case (int)ServerPacket.Ping:
            {
                long timestamp = packet.ReadLong();
                RequireConsumed(packet, "ping");
                if (!session.TrySend(Packet.Create((int)ClientPacket.Ping).Write(timestamp).ToFramed()))
                    throw new IOException("Index-server send queue is full.");
                return true;
            }
            case (int)ServerPacket.Listed:
            {
                int entryId = packet.ReadInt();
                RequireConsumed(packet, "listed");
                if (!await _server.PostAsync(() => _server.OnIndexServerListed(this, generation, entryId))
                        .ConfigureAwait(false))
                    throw new IOException("Server event loop stopped before index registration completed.");
                return false;
            }
            case (int)ServerPacket.ConfirmConnection:
            {
                int forClient = packet.ReadInt();
                RequireConsumed(packet, "confirmConnection");
                if (!await _server.PostAsync(() => _server.OnIndexServerConfirmConnection(this, generation, forClient))
                        .ConfigureAwait(false))
                    throw new IOException("Server event loop stopped before join confirmation.");
                return false;
            }
            case (int)ServerPacket.Unlisted:
                RequireConsumed(packet, "unlisted");
                await _server.PostAsync(() => _server.OnIndexServerUnlisted(this, generation)).ConfigureAwait(false);
                return false;
            default:
                _log.Debug($"Ignoring unsupported H3MP index-server packet {packetId}.");
                return false;
        }
    }

    private byte[] CreateListPacket()
    {
        string? password = _config.IndexServerPassword;
        var packet = Packet.Create((int)ClientPacket.List)
            .Write(_config.ServerName)
            .Write(_config.MaxClientCount)
            .Write(!string.IsNullOrEmpty(password));
        if (!string.IsNullOrEmpty(password))
        {
            byte[] passwordBytes = Encoding.ASCII.GetBytes(password);
            packet.Write(Convert.ToHexString(SHA256.HashData(passwordBytes)));
        }
        packet.Write(checked((ushort)_server.Port))
            .Write((byte)_config.ModlistEnforcement);
        if (_config.ModlistEnforcement != 2)
        {
            packet.Write(_config.RequiredMods.Count);
            foreach (string pluginId in _config.RequiredMods)
                packet.Write(pluginId);
        }
        return packet.ToFramed();
    }

    private void Send(int generation, byte[] framed)
    {
        if (!IsGenerationActive(generation)) return;
        IndexSession? session = Volatile.Read(ref _session);
        if (session == null || !session.TrySend(framed))
        {
            _log.Warn("Could not queue an update for the H3MP index server; reconnecting.");
            session?.Abort();
        }
    }

    private static async Task<byte[]> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] header = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < sizeof(int) or > MaxFrameBytes)
            throw new InvalidDataException($"Invalid H3MP index-server frame length {length}.");
        byte[] payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        return payload;
    }

    private static void RequireConsumed(Packet packet, string packetName)
    {
        if (packet.UnreadLength != 0)
            throw new InvalidDataException($"H3MP index-server {packetName} packet has {packet.UnreadLength} unexpected byte(s).");
    }

    private sealed class IndexSession
    {
        private readonly TcpClient _tcp;
        public Channel<byte[]> Outgoing { get; } = Channel.CreateBounded<byte[]>(
            new BoundedChannelOptions(128)
            {
                SingleReader = true,
                FullMode = BoundedChannelFullMode.Wait
            });

        public IndexSession(TcpClient tcp) => _tcp = tcp;

        public bool TrySend(byte[] framed) => Outgoing.Writer.TryWrite(framed);

        public void Abort()
        {
            Outgoing.Writer.TryComplete();
            _tcp.Close();
        }

        public void Close() => Abort();
    }
}
