using System.Globalization;
using System.Text.RegularExpressions;

namespace H3MP.DedicatedServer;

public enum LogLevel { Trace = 0, Debug = 1, Info = 2, Warn = 3, Error = 4 }

public sealed class Logger : IDisposable
{
    public LogLevel Min { get; set; } = LogLevel.Trace;
    private readonly object _gate = new();
    public Action<string>? Sink { get; set; }   // tests can capture output

    private const long MaxFileBytes = 10L * 1024 * 1024;
    private StreamWriter? _file;
    private string? _filePath;
    private long _fileBytes;
    public string? FilePath { get; private set; }

    /// <summary>Open a unique date-and-time-stamped log file based on <paramref name="path"/>.</summary>
    public void OpenFile(string path)
        => OpenFile(path, 30, 100);

    public void OpenFile(string path, int retentionDays, int maxFiles)
    {
        lock (_gate)
        {
            _file?.Dispose();
            _file = null;
            _filePath = FilePath = null;
            string fullPath = Path.GetFullPath(path);
            string? dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            string stem = Path.GetFileNameWithoutExtension(fullPath);
            string extension = Path.GetExtension(fullPath);
            CleanupOldLogs(dir, stem, extension, retentionDays, maxFiles);
            string timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff", CultureInfo.InvariantCulture);
            for (int collision = 0; ; collision++)
            {
                string suffix = collision == 0 ? "" : $"-{collision:D3}";
                string candidate = Path.Combine(dir ?? "", $"{stem}-{timestamp}{suffix}{extension}");
                try
                {
                    var fs = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);
                    _filePath = FilePath = candidate;
                    _fileBytes = 0;
                    _file = new StreamWriter(fs) { AutoFlush = true };
                    Console.WriteLine($"Logging to {candidate} (rotates at 10 MB per run).");
                    return;
                }
                catch (IOException) when (File.Exists(candidate))
                {
                    // A fast restart can reuse the timestamp; keep both runs instead of appending.
                }
            }
        }
    }

    private static void CleanupOldLogs(string? dir, string stem, string extension, int retentionDays, int maxFiles)
    {
        if (string.IsNullOrEmpty(dir)) return;
        try
        {
            var pattern = new Regex($"^{Regex.Escape(stem)}-\\d{{4}}-\\d{{2}}-\\d{{2}}_\\d{{2}}-\\d{{2}}-\\d{{2}}-\\d{{3}}(?:-\\d{{3}})?{Regex.Escape(extension)}(?:\\.1)?$", RegexOptions.CultureInvariant);
            var files = Directory.EnumerateFiles(dir)
                .Where(file => pattern.IsMatch(Path.GetFileName(file)))
                .Select(file => new FileInfo(file))
                .Where(file => file.Exists)
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .ToList();
            var cutoff = retentionDays > 0
                ? DateTime.UtcNow.AddDays(-retentionDays)
                : DateTime.MinValue;
            foreach (FileInfo file in files)
            {
                bool byAge = retentionDays > 0 && file.LastWriteTimeUtc < cutoff;
                bool byCount = maxFiles > 0 && files.IndexOf(file) >= maxFiles;
                if (!byAge && !byCount) continue;
                try { file.Delete(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void OpenWriter()
    {
        _file?.Dispose();
        var fs = new FileStream(_filePath!, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        _fileBytes = fs.Length;
        _file = new StreamWriter(fs) { AutoFlush = true };
    }

    private void WriteFile(DateTime now, LogLevel lvl, string m)
    {
        if (_file == null) return;
        try
        {
            string line = $"{now:yyyy-MM-dd HH:mm:ss.fff} [{lvl.ToString().ToUpperInvariant(),-5}] {m}";
            _file.WriteLine(line);
            _fileBytes = _file.BaseStream.Length;
            if (_fileBytes > MaxFileBytes)
            {
                _file.Dispose();
                _file = null;
                File.Move(_filePath!, _filePath + ".1", overwrite: true);
                OpenWriter();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _file?.Dispose();
            _file = null;
            Console.Error.WriteLine($"[{DateTimeOffset.Now:O}] [ERROR] File logging disabled for \"{_filePath}\": {ex.Message}");
        }
    }

    public void Trace(string m) => Write(LogLevel.Trace, m);
    public void Debug(string m) => Write(LogLevel.Debug, m);
    public void Info(string m) => Write(LogLevel.Info, m);
    public void Warn(string m) => Write(LogLevel.Warn, m);
    public void Error(string m) => Write(LogLevel.Error, m);

    public void Packet(string direction, int id, string name, int clientId, string transport,
                       int payloadBytes, ReadOnlySpan<byte> payload, bool includePayload)
    {
        if (Min > (includePayload ? LogLevel.Trace : LogLevel.Debug)) return;
        string line = $"packet {direction} {transport} client={clientId} id={id} name={name} bytes={payloadBytes}";
        if (includePayload)
        {
            int count = Math.Min(payload.Length, 48);
            line += $" hex={Convert.ToHexString(payload[..count])}";
            if (payload.Length > count) line += "...";
            Trace(line);
        }
        else
        {
            Debug(line);
        }
    }

    private void Write(LogLevel lvl, string m)
    {
        if (lvl < Min) return;
        var now = DateTime.Now;
        string line = $"{now:HH:mm:ss.fff} [{lvl.ToString().ToUpperInvariant(),-5}] {m}";
        lock (_gate)
        {
            if (Sink != null) Sink(line); else Console.WriteLine(line);
            WriteFile(now, lvl, m);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _file?.Dispose();
            _file = null;
        }
    }

    /// <summary>Make untrusted text (usernames, scene names) safe to print on one log line.</summary>
    public static string Clean(string? s, int max = 64)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var chars = s.Length > max ? s[..max] : s;
        return string.Create(chars.Length, chars, (span, src) =>
        {
            for (int i = 0; i < span.Length; i++) span[i] = char.IsControl(src[i]) ? '?' : src[i];
        });
    }
}
