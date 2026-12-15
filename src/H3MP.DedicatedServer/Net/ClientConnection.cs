using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;
using H3MP.DedicatedServer.Protocol;

namespace H3MP.DedicatedServer.Net;

internal readonly record struct QueuedUdp(string? Key, byte[] Framed);

/// <summary>
/// One connected client. Socket I/O runs on background tasks; everything they learn is handed to
/// the server's single game-loop thread via GameServer.Post, so game state is never touched
/// concurrently. A new ClientConnection object is created per connection (slot IDs are reused,
/// objects are not), so stale events from a dead connection can be recognised and ignored.
/// </summary>
public sealed class ClientConnection
{
    private const int MaxQueuedMessages = 65_536;
    private const long MaxQueuedBytes = 16L * 1024 * 1024;

    private readonly GameServer _server;
    private Stream _stream;
    private readonly bool _tlsRequired;
    private readonly TaskCompletionSource _transportReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _sendGate = new();
    private readonly Channel<byte[]> _out = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(MaxQueuedMessages)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });
    private long _queuedBytes;
    private int _closed;

    public int Id { get; }
    public Guid ConnectionIdentity { get; } = Guid.NewGuid();
    public TcpClient Tcp { get; }
    public IPAddress RemoteAddress { get; }
    public string Remote { get; }
    public long ConnectedAtMs { get; }
    /// <summary>Wall-clock connect time (Unix ms); a client's clientDisconnect only counts if sent after this.</summary>
    public long OpenedAtUnixMs { get; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public string? JoinChallenge { get; internal set; }
    public UdpSessionCrypto? UdpCrypto { get; internal set; }
    private UdpSessionCrypto? _tcpCrypto;
    public UdpSessionCrypto? TcpCrypto
    {
        get => Volatile.Read(ref _tcpCrypto);
        internal set => Volatile.Write(ref _tcpCrypto, value);
    }
    internal readonly List<(string Hash, long SeenAtMs)> RecentUdpPayloads = new();

    // --- loop-thread-only state below ---
    public IPEndPoint? UdpEndPoint { get; internal set; }
    public PlayerInfo? Player { get; internal set; }
    public int BadPackets { get; internal set; }
    internal long RateWindowStartMs { get; set; }
    internal int PacketsInWindow { get; set; }
    internal List<QueuedUdp> UdpQueue { get; } = new();

    public bool Closed => Volatile.Read(ref _closed) == 1;

    internal ClientConnection(GameServer server, int id, TcpClient tcp, long nowMs, bool tlsRequired)
    {
        _server = server;
        Id = id;
        Tcp = tcp;
        _stream = tcp.GetStream();
        _tlsRequired = tlsRequired;
        var ep = (IPEndPoint)tcp.Client.RemoteEndPoint!;
        RemoteAddress = BanList.Norm(ep.Address);   // IPv4-mapped IPv6 -> plain IPv4, so bans/limits match either way
        Remote = ep.ToString();
        ConnectedAtMs = nowMs;
    }

    internal void Start()
    {
        if (!_tlsRequired) _transportReady.TrySetResult();
        _ = Task.Run(ReadLoopAsync);
        _ = Task.Run(WriteLoopAsync);
    }

    /// <summary>Queue an already-framed ([len][payload]) buffer for TCP delivery. Thread-safe.</summary>
    public void SendTcp(byte[] framed)
    {
        if (Closed) return;
        if (framed.Length >= 8)
        {
            int id = BinaryPrimitives.ReadInt32LittleEndian(framed.AsSpan(4));
            _server.LogOutgoingPacket(this, id, framed.AsSpan(4));
        }
        lock (_sendGate)
        {
            byte[] outgoing = framed;
            if (TcpCrypto != null)
            {
                if (framed.Length < sizeof(int) + sizeof(int) ||
                    BinaryPrimitives.ReadInt32LittleEndian(framed) != framed.Length - sizeof(int))
                    throw new ArgumentException("TCP packet must be a complete length-prefixed frame.", nameof(framed));

                byte[] record = TcpCrypto.EncryptServerRecord(Id, framed.AsSpan(sizeof(int)).ToArray());
                outgoing = new byte[sizeof(int) + record.Length];
                BinaryPrimitives.WriteInt32LittleEndian(outgoing, record.Length);
                record.CopyTo(outgoing, sizeof(int));
            }
            if (Interlocked.Add(ref _queuedBytes, outgoing.Length) > MaxQueuedBytes)
            {
                Interlocked.Add(ref _queuedBytes, -outgoing.Length);
                _server.RequestDisconnect(this, "send queue overflow (client too slow)");
                return;
            }
            if (!_out.Writer.TryWrite(outgoing))
            {
                Interlocked.Add(ref _queuedBytes, -outgoing.Length);
                _server.RequestDisconnect(this, "send queue closed");
            }
        }
    }

    /// <summary>Idempotent. Stops I/O and closes the socket.</summary>
    internal void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1) return;
        _out.Writer.TryComplete();
        try { Tcp.Close(); } catch { /* already gone */ }
    }

    // [int32 length][payload] frames. Partial reads are accumulated; one read may hold many frames.
    private async Task ReadLoopAsync()
    {
        byte[] acc = new byte[8192];
        int start = 0, end = 0;
        try
        {
            if (_tlsRequired)
            {
                var tls = new SslStream(_stream, leaveInnerStreamOpen: false);
                using var timeout = new CancellationTokenSource(
                    TimeSpan.FromSeconds(_server.Config.HandshakeTimeoutSeconds));
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _server.GameTlsCertificate,
                    EnabledSslProtocols = SslProtocols.Tls12,
                    ClientCertificateRequired = false,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                }, timeout.Token).ConfigureAwait(false);
                _stream = tls;
            }
            _transportReady.TrySetResult();

            while (!Closed)
            {
                if (end == acc.Length)
                {
                    if (start > 0)
                    {
                        Buffer.BlockCopy(acc, start, acc, 0, end - start);
                        end -= start;
                        start = 0;
                    }
                    else Array.Resize(ref acc, acc.Length * 2);   // one frame bigger than the buffer
                }

                int n = await _stream.ReadAsync(acc.AsMemory(end)).ConfigureAwait(false);
                if (n == 0)
                {
                    await _server.PostAsync(() => _server.Disconnect(this, "connection closed by client")).ConfigureAwait(false);
                    return;
                }
                end += n;

                while (end - start >= 4)
                {
                    int len = BinaryPrimitives.ReadInt32LittleEndian(acc.AsSpan(start));
                    int maxFrameLength = TcpCrypto == null
                        ? _server.Config.MaxPacketBytes
                        : checked(_server.Config.MaxPacketBytes + UdpSessionCrypto.MaxOverhead);
                    if (len <= 0 || len > maxFrameLength)
                    {
                        await _server.PostAsync(() => _server.Disconnect(this, $"invalid packet length {len}")).ConfigureAwait(false);
                        return;
                    }
                    if (end - start - 4 < len) break;   // wait for the rest of this frame

                    byte[] payload = acc.AsSpan(start + 4, len).ToArray();
                    start += 4 + len;
                    bool secure = TcpCrypto != null;
                    if (secure)
                    {
                            UdpDecryptStatus status = TcpCrypto!.TryDecryptClientRecord(Id, payload, out byte[] plaintext);
                            if (status != UdpDecryptStatus.Success ||
                                plaintext.Length < sizeof(int) ||
                                plaintext.Length > _server.Config.MaxPacketBytes)
                            {
                                await _server.PostAsync(() =>
                                    _server.Disconnect(this, $"invalid authenticated TCP record ({status})"))
                                    .ConfigureAwait(false);
                                return;
                            }
                            payload = plaintext;
                    }

                    bool isHandshake = !secure && payload.Length >= sizeof(int) &&
                            BinaryPrimitives.ReadInt32LittleEndian(payload) == (int)ClientPackets.welcomeReceived;
                    var processed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    if (!await _server.PostNetworkAsync(() =>
                            {
                                try { _server.HandlePacket(this, payload, udp: false); }
                                finally { processed.TrySetResult(); }
                            }, payload.Length)
                            .ConfigureAwait(false))
                    {
                        Close();
                        return;
                    }
                    if (isHandshake)
                    {
                            await processed.Task.ConfigureAwait(false);
                            if (Closed) return;
                    }
                }
                if (start == end) start = end = 0;
            }
        }
        catch (Exception ex)
        {
            _transportReady.TrySetException(ex);
            if (!Closed)
                await _server.PostAsync(() => _server.Disconnect(this, "read error: " + ex.Message))
                    .ConfigureAwait(false);
        }
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            await _transportReady.Task.ConfigureAwait(false);
            await foreach (byte[] data in _out.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                await _stream.WriteAsync(data).ConfigureAwait(false);
                Interlocked.Add(ref _queuedBytes, -data.Length);
            }
        }
        catch (Exception ex)
        {
            if (!Closed)
                await _server.PostAsync(() => _server.Disconnect(this, "send failed: " + ex.Message))
                    .ConfigureAwait(false);
        }
    }
}
