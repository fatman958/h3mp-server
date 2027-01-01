using System.Text.Json;

namespace H3MP.DedicatedServer;

/// <summary>
/// Server settings. Property names match the mod's Config.json so you can reuse that file as-is;
/// keys this server has no use for (IP, Username, ISList, UPnP, ...) are simply ignored.
/// </summary>
public sealed class ServerConfig
{
    public int Port { get; set; } = 7863;
    public int MaxClientCount { get; set; } = 5;
    public int TickRate { get; set; } = 60;
    public string ServerName { get; set; } = "Default Server Name";

    // In the mod these are wristmenu toggles that only the host can change. A dedicated server
    // has no host player, so they become static settings that are sent to every client on join.
    public bool ColorByIFF { get; set; } = false;
    /// <summary>0: All, 1: Friendly only (same IFF), 2: None</summary>
    public int NameplateMode { get; set; } = 1;
    /// <summary>0: All, 1: Friendly only (same IFF), 2: None</summary>
    public int RadarMode { get; set; } = 0;
    public bool RadarColor { get; set; } = true;
    /// <summary>Per scene and instance max-health configuration sent in the welcome packet.</summary>
    public Dictionary<string, Dictionary<int, MaxHealthSetting>> MaxHealthByInstanceByScene { get; set; } = new();

    /// <summary>
    /// Address to listen on. "0.0.0.0" = IPv4 only (default, same as before). "::" = dual-stack:
    /// IPv6 and IPv4 clients on the same port (needs IPv6 enabled on the host).
    /// </summary>
    public string ListenAddress { get; set; } = "0.0.0.0";
    /// <summary>Base path for a unique date-and-time-stamped log file per process run; empty/null = console only.</summary>
    public string? LogFile { get; set; } = "logs/h3mp-server.log";
    /// <summary>Minimum log level: Trace, Debug, Info, Warn, or Error. Trace captures all diagnostics.</summary>
    public string MinimumLogLevel { get; set; } = "Trace";
    /// <summary>Include truncated packet-body hex in Trace packet logs. Can expose gameplay data.</summary>
    public bool LogPacketPayloads { get; set; }
    /// <summary>Delete timestamped log files older than this many days; 0 disables age cleanup.</summary>
    public int LogRetentionDays { get; set; } = 30;
    /// <summary>Maximum timestamped log files retained in the log directory; 0 disables count cleanup.</summary>
    public int LogMaxFiles { get; set; } = 100;
    /// <summary>Enable H3MPV2 explicit laser relay metrics and state diagnostics.</summary>
    public bool LaserRelayEnabled { get; set; } = true;
    /// <summary>One IP per line ('#' comments allowed). Loaded at start, rewritten by the ban/unban commands. Empty = not persisted.</summary>
    public string? BanFile { get; set; } = "bans.txt";
    /// <summary>Simultaneous connections allowed per source IP. 0 = unlimited.</summary>
    public int MaxConnectionsPerIp { get; set; } = 4;
    /// <summary>New TCP connections allowed per source IP per minute. 0 = unlimited.</summary>
    public int MaxConnectsPerIpPerMinute { get; set; } = 30;
    /// <summary>Packets (TCP, UDP, and each item of a batch) one client may send per second before it is dropped. 0 = unlimited.</summary>
    public int MaxPacketsPerSecond { get; set; } = 10000;

    /// <summary>Seconds a fresh TCP connection may take to complete the welcome handshake.</summary>
    public int HandshakeTimeoutSeconds { get; set; } = 15;
    /// <summary>Largest single packet accepted from a client (bytes).</summary>
    public int MaxPacketBytes { get; set; } = 4 * 1024 * 1024;
    /// <summary>Maximum number of cached tracked objects kept by the dedicated server.</summary>
    public int MaxTrackedObjects { get; set; } = 10000;
    /// <summary>Maximum total size of cached tracked-object packets (bytes).</summary>
    public long MaxObjectCacheBytes { get; set; } = 128L * 1024 * 1024;
    /// <summary>Register this server with the H3MP public index server.</summary>
    public bool IndexServerEnabled { get; set; }
    /// <summary>H3MP index-server hostname or IP address.</summary>
    public string IndexServerAddress { get; set; } = "h3mp.tommysoucy.vip";
    /// <summary>H3MP index-server TCP port.</summary>
    public int IndexServerPort { get; set; } = 7862;
    /// <summary>Optional password used to protect joins through the H3MP server browser.</summary>
    public string? IndexServerPassword { get; set; }
    /// <summary>0: exact mod-list match, 1: require listed mods, 2: no mod-list enforcement.</summary>
    public int ModlistEnforcement { get; set; } = 2;
    /// <summary>Plugin IDs advertised to H3MP browser clients when mod-list enforcement is enabled.</summary>
    public List<string> RequiredMods { get; set; } = new();
    /// <summary>Shared secret required by secure clients and used to derive per-connection transport keys.</summary>
    public string? JoinPassword { get; set; }
    /// <summary>Require a per-connection proof for JoinPassword; plaintext password authentication is unsupported.</summary>
    public bool JoinChallengeEnabled { get; set; } = true;
    /// <summary>Require authenticated, encrypted UDP from clients advertising H3MP-UDP-1.</summary>
    public bool UdpEncryptionRequired { get; set; } = true;
    /// <summary>Require authenticated, encrypted TCP from clients advertising H3MP-SECURE-1.</summary>
    public bool TcpEncryptionRequired { get; set; } = true;
    /// <summary>PKCS#12 game TLS certificate path; a persistent self-signed certificate is created if the file is absent.</summary>
    public string? GameTlsCertificatePath { get; set; }
    /// <summary>Optional password for the configured or generated game TLS PKCS#12 file.</summary>
    public string? GameTlsCertificatePassword { get; set; }
    /// <summary>Reject exact repeated UDP payloads seen within this many seconds; 0 disables replay screening.</summary>
    public int UdpReplayWindowSeconds { get; set; }
    /// <summary>Use TLS when connecting to the H3MP index server.</summary>
    public bool IndexServerTlsEnabled { get; set; } = true;
    /// <summary>Optional TLS certificate hostname override for the index server.</summary>
    public string? IndexServerTlsName { get; set; }
    /// <summary>Only for legacy index servers that do not support TLS. Never enable in public deployments.</summary>
    public bool IndexServerAllowPlaintext { get; set; }

    /// <summary>JSON file used for persistent profiles, run summaries, parties, and loadouts.</summary>
    public string? FeatureDataFile { get; set; } = "feature-data.json";
    /// <summary>Protocol version advertised to H3MP side-mod clients.</summary>
    public string FeatureProtocolVersion { get; set; } = "2.3";
    /// <summary>Minimum side-mod version accepted for feature packets.</summary>
    public string MinimumSideModVersion { get; set; } = "2.3.0";
    /// <summary>Maximum seconds a reconnect record remains valid.</summary>
    public int ReconnectGraceSeconds { get; set; } = 300;
    /// <summary>Numeric player slots granted server-administration authority.</summary>
    public List<int> AdminPlayerIds { get; set; } = new();

    /// <summary>
    /// EXPERIMENTAL stopgap. Unhandled client packets are forwarded unparsed to other players in the
    /// sender's scene+instance when their name matches a ServerPackets entry.
    /// </summary>
    public bool PassthroughRelay { get; set; }

    /// <summary>Optional loopback HTTP port for Prometheus-style server metrics. 0 disables it.</summary>
    public int MetricsPort { get; set; } = 0;
    /// <summary>Interface used by the optional metrics HTTP listener.</summary>
    public string MetricsListenAddress { get; set; } = "127.0.0.1";

    public static ServerConfig Load(string? path)
    {
        if (path == null) return new ServerConfig();
        var opts = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        return JsonSerializer.Deserialize<ServerConfig>(File.ReadAllText(path), opts) ?? new ServerConfig();
    }

    /// <summary>Clamp values into ranges the protocol can represent.</summary>
    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(ServerName)) ServerName = "Default Server Name";
        MaxHealthByInstanceByScene ??= new Dictionary<string, Dictionary<int, MaxHealthSetting>>();
        if (string.IsNullOrWhiteSpace(MinimumLogLevel)) MinimumLogLevel = "Trace";
        LogRetentionDays = Math.Max(0, LogRetentionDays);
        LogMaxFiles = Math.Max(0, LogMaxFiles);
        UdpReplayWindowSeconds = Math.Max(0, UdpReplayWindowSeconds);
        Port = Math.Clamp(Port, 0, 65535);
        MaxClientCount = Math.Clamp(MaxClientCount, 1, 1024);
        TickRate = Math.Clamp(TickRate, 1, 255);          // sent to clients as a single byte
        NameplateMode = Math.Clamp(NameplateMode, 0, 2);
        RadarMode = Math.Clamp(RadarMode, 0, 2);
        HandshakeTimeoutSeconds = Math.Max(1, HandshakeTimeoutSeconds);
        MaxConnectionsPerIp = Math.Max(0, MaxConnectionsPerIp);
        MaxConnectsPerIpPerMinute = Math.Max(0, MaxConnectsPerIpPerMinute);
        MaxPacketsPerSecond = Math.Max(0, MaxPacketsPerSecond);
        if (string.IsNullOrWhiteSpace(ListenAddress)) ListenAddress = "0.0.0.0";
        if (string.IsNullOrWhiteSpace(IndexServerAddress)) IndexServerAddress = "h3mp.tommysoucy.vip";
        if (string.IsNullOrWhiteSpace(GameTlsCertificatePath)) GameTlsCertificatePath = null;
        ModlistEnforcement = Math.Clamp(ModlistEnforcement, 0, 2);
        RequiredMods ??= new List<string>();
        if (RequiredMods.Count > 512)
            throw new InvalidOperationException("RequiredMods may contain at most 512 plugin IDs.");
        for (int i = 0; i < RequiredMods.Count; i++)
        {
            string? pluginId = RequiredMods[i];
            if (string.IsNullOrWhiteSpace(pluginId) || pluginId.Length > 256 ||
                pluginId.Any(character => character < 0x20 || character > 0x7e))
                throw new InvalidOperationException(
                    "RequiredMods entries must be non-empty printable ASCII plugin IDs of at most 256 characters.");
            RequiredMods[i] = pluginId;
        }
        RequiredMods = RequiredMods.Distinct(StringComparer.Ordinal).ToList();
        IndexServerPort = Math.Clamp(IndexServerPort, 1, 65535);
        MetricsPort = Math.Clamp(MetricsPort, 0, 65535);
        if (string.IsNullOrWhiteSpace(MetricsListenAddress)) MetricsListenAddress = "127.0.0.1";
        if (string.IsNullOrWhiteSpace(FeatureDataFile)) FeatureDataFile = null;
        if (string.IsNullOrWhiteSpace(FeatureProtocolVersion)) FeatureProtocolVersion = "2.3";
        if (string.IsNullOrWhiteSpace(MinimumSideModVersion)) MinimumSideModVersion = "2.3.0";
        ReconnectGraceSeconds = Math.Clamp(ReconnectGraceSeconds, 30, 3600);
        AdminPlayerIds ??= new List<int>();
        AdminPlayerIds = AdminPlayerIds.Where(id => id >= 1).Distinct().ToList();
        MaxPacketBytes = Math.Clamp(MaxPacketBytes, 1024, 64 * 1024 * 1024);
        MaxTrackedObjects = Math.Clamp(MaxTrackedObjects, 1, 1_000_000);
        MaxObjectCacheBytes = Math.Clamp(MaxObjectCacheBytes, 1024 * 1024, 1024L * 1024 * 1024);
    }
}

public sealed class MaxHealthSetting
{
    public int Index { get; set; } = -1;
    public float Original { get; set; } = -1f;
}
