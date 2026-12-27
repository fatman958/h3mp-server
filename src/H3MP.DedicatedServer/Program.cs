using System.Runtime.InteropServices;
using System.Text.Json;
using H3MP.DedicatedServer;
using H3MP.DedicatedServer.Net;

// Usage: H3MP.DedicatedServer [--config Config.json] [--port N] [--max-clients N]
//                             [--tick-rate N] [--name "My Server"] [-v|--verbose]

string? configPath = null;
int? port = null, maxClients = null, tickRate = null, metricsPort = null;
string? name = null, listen = null, logFile = null, logLevel = null;
bool noConsole = false;
var log = new Logger();

try
{
    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--config": configPath = Next(); break;
            case "--port": port = ParseInt(Next(), "--port", 1, 65535); break;
            case "--max-clients": maxClients = ParseInt(Next(), "--max-clients", 1, 1024); break;
            case "--tick-rate": tickRate = ParseInt(Next(), "--tick-rate", 1, 255); break;
            case "--name": name = Next(); break;
            case "--listen": listen = Next(); break;
            case "--log-file": logFile = Next(); break;
            case "--log-level": logLevel = Next(); break;
            case "--metrics-port": metricsPort = ParseInt(Next(), "--metrics-port", 0, 65535); break;
            case "--no-console": noConsole = true; break;
            case "-v": case "--verbose": log.Min = LogLevel.Debug; break;
            case "-h": case "--help":
                PrintHelp();
                return 0;
            default:
                throw new ArgumentException($"Unknown argument \"{args[i]}\".");
        }
        string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
    }
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine("Run with --help for usage.");
    return 2;
}

static int ParseInt(string value, string name, int min, int max)
{
    if (!int.TryParse(value, out int parsed) || parsed < min || parsed > max)
        throw new ArgumentException($"{name} must be an integer between {min} and {max}.");
    return parsed;
}

static void PrintHelp()
{
    Console.WriteLine("H3MP.DedicatedServer [--config Config.json] [--port N] [--max-clients N] [--tick-rate N] [--name S]\n" +
                      "                      [--listen ADDR] [--log-file PATH] [--log-level LEVEL] [--metrics-port N] [--no-console] [-v]\n" +
                      "Admin commands are read from stdin; type 'help' while running.");
}

// Config.json from the mod works as-is; if no path is given, pick up ./Config.json when present.
configPath ??= File.Exists("Config.json") ? "Config.json" : null;
ServerConfig config;
try
{
    config = ServerConfig.Load(configPath);
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
{
    Console.Error.WriteLine($"Could not load configuration file \"{configPath}\": {ex.Message}");
    return 2;
}
if (Environment.GetEnvironmentVariable("INDEX_SERVER_ENABLED") is { } indexEnabled)
{
    indexEnabled = indexEnabled.Trim();
    bool enabled;
    if (!bool.TryParse(indexEnabled, out enabled) &&
        !(indexEnabled == "1" && (enabled = true)) &&
        !(indexEnabled == "0" && (enabled = false)))
    {
        Console.Error.WriteLine("INDEX_SERVER_ENABLED must be true/false or 1/0.");
        return 2;
    }
    config.IndexServerEnabled = enabled;
}
if (Environment.GetEnvironmentVariable("INDEX_SERVER_ADDRESS") is { } indexAddress)
    config.IndexServerAddress = indexAddress;
if (Environment.GetEnvironmentVariable("INDEX_SERVER_PORT") is { } indexPort)
{
    if (!int.TryParse(indexPort, out int parsedIndexPort))
    {
        Console.Error.WriteLine("INDEX_SERVER_PORT must be an integer.");
        return 2;
    }
    config.IndexServerPort = parsedIndexPort;
}
if (Environment.GetEnvironmentVariable("TICK_RATE") is { } tickRateEnvironment)
{
    if (!int.TryParse(tickRateEnvironment, out int parsedTickRate) || parsedTickRate is < 1 or > 255)
    {
        Console.Error.WriteLine("TICK_RATE must be an integer between 1 and 255.");
        return 2;
    }
    config.TickRate = parsedTickRate;
}
if (Environment.GetEnvironmentVariable("SERVER_PASSWORD") is { } serverPassword)
    config.IndexServerPassword = serverPassword;
if (Environment.GetEnvironmentVariable("JOIN_PASSWORD") is { } joinPassword)
    config.JoinPassword = joinPassword;
if (Environment.GetEnvironmentVariable("UDP_ENCRYPTION_REQUIRED") is { } udpEncryptionRequired)
{
    if (!bool.TryParse(udpEncryptionRequired, out bool required))
    {
        Console.Error.WriteLine("UDP_ENCRYPTION_REQUIRED must be true or false.");
        return 2;
    }
    config.UdpEncryptionRequired = required;
}
if (Environment.GetEnvironmentVariable("TCP_ENCRYPTION_REQUIRED") is { } tcpEncryptionRequired)
{
    if (!bool.TryParse(tcpEncryptionRequired, out bool required))
    {
        Console.Error.WriteLine("TCP_ENCRYPTION_REQUIRED must be true or false.");
        return 2;
    }
    config.TcpEncryptionRequired = required;
}
if (Environment.GetEnvironmentVariable("GAME_TLS_CERTIFICATE_PATH") is { } gameTlsCertificatePath)
    config.GameTlsCertificatePath = gameTlsCertificatePath;
if (Environment.GetEnvironmentVariable("GAME_TLS_CERTIFICATE_PASSWORD") is { } gameTlsCertificatePassword)
    config.GameTlsCertificatePassword = gameTlsCertificatePassword;
if (Environment.GetEnvironmentVariable("INDEX_SERVER_TLS_ENABLED") is { } tlsEnabled)
{
    if (!bool.TryParse(tlsEnabled, out bool enabled))
    {
        Console.Error.WriteLine("INDEX_SERVER_TLS_ENABLED must be true or false.");
        return 2;
    }
    config.IndexServerTlsEnabled = enabled;
}
if (Environment.GetEnvironmentVariable("INDEX_SERVER_TLS_NAME") is { } tlsName)
    config.IndexServerTlsName = tlsName;
if (Environment.GetEnvironmentVariable("INDEX_SERVER_ALLOW_PLAINTEXT") is { } allowPlaintext)
{
    if (!bool.TryParse(allowPlaintext, out bool enabled))
    {
        Console.Error.WriteLine("INDEX_SERVER_ALLOW_PLAINTEXT must be true or false.");
        return 2;
    }
    config.IndexServerAllowPlaintext = enabled;
}
if (Environment.GetEnvironmentVariable("FEATURE_DATA_FILE") is { } featureDataFile)
    config.FeatureDataFile = featureDataFile;
if (Environment.GetEnvironmentVariable("FEATURE_PROTOCOL_VERSION") is { } featureProtocolVersion)
    config.FeatureProtocolVersion = featureProtocolVersion;
if (Environment.GetEnvironmentVariable("MINIMUM_SIDE_MOD_VERSION") is { } minimumSideModVersion)
    config.MinimumSideModVersion = minimumSideModVersion;
if (Environment.GetEnvironmentVariable("RECONNECT_GRACE_SECONDS") is { } reconnectGraceSeconds)
{
    if (!int.TryParse(reconnectGraceSeconds, out int parsedReconnectGraceSeconds))
    {
        Console.Error.WriteLine("RECONNECT_GRACE_SECONDS must be an integer.");
        return 2;
    }
    config.ReconnectGraceSeconds = parsedReconnectGraceSeconds;
}
if (Environment.GetEnvironmentVariable("ADMIN_PLAYER_IDS") is { } adminPlayerIds)
{
    config.AdminPlayerIds = adminPlayerIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(value => int.TryParse(value, out int id) ? id : -1)
        .Where(id => id > 0).Distinct().ToList();
}
if (port != null) config.Port = port.Value;
if (maxClients != null) config.MaxClientCount = maxClients.Value;
if (tickRate != null) config.TickRate = tickRate.Value;
if (name != null) config.ServerName = name;
if (listen != null) config.ListenAddress = listen;
if (logFile != null) config.LogFile = logFile;
if (metricsPort != null) config.MetricsPort = metricsPort.Value;
if (logLevel != null) config.MinimumLogLevel = logLevel;
if (!Enum.TryParse(config.MinimumLogLevel, true, out LogLevel minimumLogLevel) ||
    !Enum.IsDefined(minimumLogLevel))
{
    Console.Error.WriteLine($"Invalid MinimumLogLevel \"{config.MinimumLogLevel}\". Use Trace, Debug, Info, Warn, or Error.");
    return 2;
}
log.Min = minimumLogLevel;
if ((args.Contains("-v") || args.Contains("--verbose")) && log.Min > LogLevel.Debug)
    log.Min = LogLevel.Debug;
if (!string.IsNullOrWhiteSpace(config.LogFile))
{
    try { log.OpenFile(config.LogFile, config.LogRetentionDays, config.LogMaxFiles); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        log.Warn($"Could not open log file {config.LogFile}: {ex.Message}. Logging to console only.");
    }
}
log.Info(configPath != null ? $"Loaded config from {configPath}" : "No Config.json found, using defaults.");
if (config.PassthroughRelay)
    log.Warn("PassthroughRelay is enabled. Unvalidated client packets may be relayed to players.");

var server = new GameServer(config, log);
try { server.Start(); }
catch (System.Net.Sockets.SocketException ex)
{
    log.Error($"Could not bind {config.ListenAddress}:{config.Port}: {ex.Message}");
    return 1;
}
catch (ArgumentException ex)
{
    log.Error(ex.Message);
    return 1;
}
catch (InvalidOperationException ex)
{
    log.Error(ex.Message);
    return 2;
}

var done = new TaskCompletionSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; done.TrySetResult(); };
// Cancel = true stops the runtime from terminating the process the moment this handler returns,
// so StopAsync gets to finish (notify clients, close sockets).
using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx => { ctx.Cancel = true; done.TrySetResult(); });

if (!noConsole)
{
    // Admin commands. At EOF (e.g. `docker run` without -i, or a systemd service) the reader just ends.
    var admin = new AdminConsole(server, () => done.TrySetResult());
    _ = Task.Run(async () =>
    {
        try
        {
            string? line;
            while ((line = await Console.In.ReadLineAsync()) != null)
            {
                string cmd = line;
                if (!await server.PostAsync(() =>
                {
                    string output = admin.Execute(cmd);
                    if (output.Length > 0) Console.WriteLine(output);
                }))
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    });
}

await done.Task;
await server.StopAsync();
log.Dispose();
return 0;
