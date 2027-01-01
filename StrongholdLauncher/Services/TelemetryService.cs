using System.Text;
using System.Text.RegularExpressions;

namespace StrongholdLauncher.Services;

/// <summary>
/// Local-only error logger. The launcher is fully offline: nothing is ever uploaded,
/// every event is appended to the local errors.log under the app data folder.
/// </summary>
public sealed partial class TelemetryService : IDisposable
{
    public static TelemetryService Instance { get; } = new();

    public static string LogsDir => Path.Combine(LocalSettingsStore.AppDataDir, "logs");
    public static string ErrorLogPath => Path.Combine(LogsDir, "errors.log");

    private const int MaxMessageLen = 2000;
    private static readonly Regex BearerRx = new(@"Bearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.Compiled);
    private static readonly Regex SecretKvRx = new(@"((?:api[_-]?key|token|password|secret|session|authorization)\s*[=:]\s*)(\"?)([^\"'\s,;]+)\2",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private bool _initialized;

    public void Initialize(bool uploadEnabled = true)
    {
        // Offline launcher: no upload channel is ever configured.
        _initialized = true;
        try { Directory.CreateDirectory(LogsDir); } catch { }
    }

    public void LogLocalOnly(string level, string source, string category, string message, Exception? ex = null)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine($"[{DateTime.UtcNow:O}] [{level.ToUpperInvariant()}] [{source}/{category}] {Sanitize(message)}");
            if (ex != null)
                sb.AppendLine(FormatException(ex));
            AppendToErrorLog(sb.ToString());
        }
        catch { }
    }

    public string ReportException(
        Exception ex,
        string source,
        string category,
        string severity = "error",
        string? customMessage = null,
        string? extraContext = null,
        string? logBundle = null,
        bool sendToServer = true,
        bool skipIfTransientOffline = false,
        bool blockBrieflyOnFatal = false)
    {
        var reportId = Guid.NewGuid().ToString("N")[..12];
        var msg = string.IsNullOrWhiteSpace(customMessage)
            ? (string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message)
            : $"{customMessage} — {ex.Message}";

        var detailsSb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(extraContext))
        {
            detailsSb.AppendLine(extraContext.Trim());
            detailsSb.AppendLine("--- Exception ---");
        }
        detailsSb.Append(FormatException(ex));

        LogLocalOnly(severity, source, category, $"{msg} (id={reportId})");
        if (!string.IsNullOrWhiteSpace(logBundle))
            LogLocalOnly(severity, source, category, "log bundle:\n" + logBundle);
        return reportId;
    }

    public string ReportEvent(
        string source,
        string severity,
        string category,
        string errorType,
        string message,
        string? details = null,
        string? logBundle = null,
        long? exitCode = null,
        double? sessionDurationSec = null,
        bool sendToServer = true,
        bool bypassDedup = false,
        bool blockBrieflyOnFatal = false,
        DateTime? occurredUtc = null,
        string? systemInfoOverride = null)
    {
        var reportId = Guid.NewGuid().ToString("N")[..12];
        var line = $"event id={reportId} source={Sanitize(source)} severity={severity} category={category} type={Sanitize(errorType)} msg={Sanitize(message)}";
        if (exitCode.HasValue) line += $" exitCode={exitCode.Value}";
        if (sessionDurationSec.HasValue) line += $" durationSec={sessionDurationSec.Value:0}";
        LogLocalOnly(severity, source, category, line);
        if (!string.IsNullOrWhiteSpace(details))
            LogLocalOnly(severity, source, category, "details:\n" + details);
        if (!string.IsNullOrWhiteSpace(logBundle))
            LogLocalOnly(severity, source, category, "log bundle:\n" + logBundle);
        return reportId;
    }

    public static string ReadTailSafe(string path, int maxChars)
    {
        try
        {
            if (!File.Exists(path)) return string.Empty;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var len = Math.Min((int)fs.Length, maxChars);
            if (len <= 0) return string.Empty;
            var buf = new byte[len];
            fs.Seek(fs.Length - len, SeekOrigin.Begin);
            fs.ReadExactly(buf, 0, len);
            return Encoding.UTF8.GetString(buf);
        }
        catch { return string.Empty; }
    }

    public static string BuildLauncherLogBundle(bool includeDownloadLog = false, int errorLogChars = 16_000, int downloadLogChars = 32_000)
    {
        var sb = new StringBuilder();
        var errTail = ReadTailSafe(ErrorLogPath, errorLogChars);
        if (!string.IsNullOrWhiteSpace(errTail))
        {
            sb.AppendLine("=== launcher errors.log (tail) ===");
            sb.AppendLine(errTail.TrimEnd());
        }
        return sb.ToString();
    }

    public static string Sanitize(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        var s = BearerRx.Replace(input, "Bearer [REDACTED]");
        s = SecretKvRx.Replace(s, "$1$2[REDACTED]");
        return s;
    }

    public void FlushBlockingForCrash(TimeSpan timeout)
    {
        // Local-only logger: logs are written synchronously, nothing to flush.
    }

    public void Dispose()
    {
    }

    private static void AppendToErrorLog(string text)
    {
        try
        {
            Directory.CreateDirectory(LogsDir);
            File.AppendAllText(ErrorLogPath, text + Environment.NewLine);
        }
        catch { }
    }

    private static string FormatException(Exception ex)
    {
        var sb = new StringBuilder();
        var cur = ex;
        int depth = 0;
        while (cur != null && depth < 4)
        {
            sb.AppendLine($"--- {cur.GetType().FullName}: {cur.Message}");
            if (!string.IsNullOrWhiteSpace(cur.StackTrace))
                sb.AppendLine(cur.StackTrace);
            cur = cur.InnerException;
            depth++;
        }
        return sb.ToString();
    }

    private static string Truncate(string s, int max)
        => s.Length <= max ? s : s[..max];
}
