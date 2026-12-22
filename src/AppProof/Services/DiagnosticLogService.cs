using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;

namespace AppProof.Services;

public sealed class DiagnosticLogService
{
    private const int MaxOperationLogFiles = 40;
    private const int MaxCrashLogFiles = 20;

    private readonly string _appDataDirectory;

    public DiagnosticLogService(string? baseDirectory = null)
    {
        _appDataDirectory = baseDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppProof");
    }

    public string AppDataDirectory => _appDataDirectory;
    public string LogsDirectory => Path.Combine(_appDataDirectory, "logs");
    public string LastCrashLogPath => Path.Combine(LogsDirectory, "last-crash.log");

    public string EnsureLogsDirectoryExists()
    {
        Directory.CreateDirectory(LogsDirectory);
        return LogsDirectory;
    }

    public OperationLogSession StartOperationLog(
        string operationKind,
        string packageId,
        string? appName = null,
        string? fromVersion = null,
        string? toVersion = null)
    {
        try
        {
            Directory.CreateDirectory(LogsDirectory);
            var safeKind = SanitizeFileSegment(operationKind, "operation");
            var safeId = SanitizeFileSegment(packageId, "package");
            var timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var filePath = Path.Combine(LogsDirectory, $"{safeKind}-{timestamp}-{safeId}.log");
            if (File.Exists(filePath))
            {
                filePath = Path.Combine(LogsDirectory, $"{safeKind}-{timestamp}-{safeId}-{Guid.NewGuid().ToString("N")[..6]}.log");
            }

            var stream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true
            };

            var session = new OperationLogSession(filePath, writer);
            session.WriteRawLine($"=== AppProof {operationKind} Log ===");
            session.WriteRawLine($"Timestamp : {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
            session.WriteRawLine($"AppProof  : v{GetAppVersion()} (Admin: {ElevationService.IsRunningAsAdministrator()})");
            if (!string.IsNullOrWhiteSpace(appName))
            {
                session.WriteRawLine($"App       : {appName}");
            }

            session.WriteRawLine($"PackageId : {packageId}");
            if (!string.IsNullOrWhiteSpace(fromVersion) || !string.IsNullOrWhiteSpace(toVersion))
            {
                session.WriteRawLine($"Version   : {fromVersion ?? "?"} -> {toVersion ?? "?"}");
            }

            session.WriteRawLine(new string('-', 60));

            PruneOldFiles("update-*.log", MaxOperationLogFiles);
            PruneOldFiles("rollback-*.log", MaxOperationLogFiles);
            PruneOldFiles("restore-*.log", MaxOperationLogFiles);
            return session;
        }
        catch
        {
            return OperationLogSession.Null;
        }
    }

    public string? WriteCrashLog(string source, Exception? exception)
    {
        try
        {
            Directory.CreateDirectory(LogsDirectory);
            var timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var crashPath = Path.Combine(LogsDirectory, $"crash-{timestamp}.log");
            if (File.Exists(crashPath))
            {
                crashPath = Path.Combine(LogsDirectory, $"crash-{timestamp}-{Guid.NewGuid().ToString("N")[..6]}.log");
            }

            var report = BuildCrashReport(source, exception);
            var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            File.WriteAllText(crashPath, report, encoding);
            File.WriteAllText(LastCrashLogPath, report, encoding);
            PruneOldFiles("crash-*.log", MaxCrashLogFiles);
            return crashPath;
        }
        catch
        {
            return null;
        }
    }

    internal static string BuildCrashReport(string source, Exception? exception)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== AppProof Crash / Unhandled Exception Report ===");
        sb.AppendLine($"Timestamp : {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"Source    : {source}");
        sb.AppendLine($"AppProof  : v{GetAppVersion()}");
        sb.AppendLine($"OS        : {Environment.OSVersion}");
        sb.AppendLine($".NET      : {Environment.Version}");
        sb.AppendLine($"64-bit    : {Environment.Is64BitProcess}");

        try
        {
            using var proc = Process.GetCurrentProcess();
            sb.AppendLine($"Memory    : WorkingSet={proc.WorkingSet64 / (1024 * 1024)} MB, Private={proc.PrivateMemorySize64 / (1024 * 1024)} MB");
        }
        catch
        {
            // Ignore process metric errors during crash reporting.
        }

        sb.AppendLine(new string('-', 60));
        if (exception is null)
        {
            sb.AppendLine("No exception object was available.");
        }
        else
        {
            sb.AppendLine(exception.ToString());
        }

        return sb.ToString();
    }

    internal static string SanitizeFileSegment(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(Math.Min(value.Length, 64));
        foreach (var ch in value.Trim())
        {
            if (sb.Length >= 64)
            {
                break;
            }

            if (char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_')
            {
                sb.Append(ch);
            }
            else if (Array.IndexOf(invalid, ch) >= 0 || char.IsWhiteSpace(ch))
            {
                sb.Append('_');
            }
            else
            {
                sb.Append('_');
            }
        }

        var cleaned = sb.ToString().Trim('_', '.');
        return string.IsNullOrWhiteSpace(cleaned) ? fallback : cleaned;
    }

    private void PruneOldFiles(string searchPattern, int maxToKeep)
    {
        try
        {
            var files = new DirectoryInfo(LogsDirectory)
                .GetFiles(searchPattern)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Skip(maxToKeep);

            foreach (var file in files)
            {
                try
                {
                    file.Delete();
                }
                catch
                {
                    // Ignore locked or already deleted log files.
                }
            }
        }
        catch
        {
            // Best-effort pruning only.
        }
    }

    private static string GetAppVersion()
    {
        var assembly = typeof(DiagnosticLogService).Assembly;
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plusIndex = info.IndexOf('+');
            return plusIndex > 0 ? info[..plusIndex] : info;
        }

        return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }
}

public sealed class OperationLogSession : IDisposable
{
    public static OperationLogSession Null { get; } = new(null, null);

    private readonly object _writeLock = new();
    private StreamWriter? _writer;
    private bool _disposed;

    internal OperationLogSession(string? filePath, StreamWriter? writer)
    {
        FilePath = filePath;
        _writer = writer;
    }

    public string? FilePath { get; }

    public void WriteLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || _writer is null)
        {
            return;
        }

        WriteRawLine($"[{DateTime.Now:HH:mm:ss}] {line}");
    }

    internal void WriteRawLine(string line)
    {
        if (_writer is null)
        {
            return;
        }

        lock (_writeLock)
        {
            if (_disposed || _writer is null)
            {
                return;
            }

            try
            {
                _writer.WriteLine(line);
            }
            catch
            {
                // Never allow log I/O failures to interrupt or crash an update.
            }
        }
    }

    public void WriteFooter(bool succeeded, int exitCode, string? errorSummary)
    {
        if (_writer is null)
        {
            return;
        }

        WriteRawLine(new string('-', 60));
        WriteRawLine($"Finished  : {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        WriteRawLine($"Outcome   : {(succeeded ? "Succeeded" : "Failed")} (ExitCode: {exitCode})");
        if (!string.IsNullOrWhiteSpace(errorSummary))
        {
            WriteRawLine($"Summary   : {errorSummary}");
        }
    }

    public void Dispose()
    {
        if (ReferenceEquals(this, Null))
        {
            return;
        }

        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                _writer?.Dispose();
            }
            catch
            {
                // Ignore dispose errors.
            }
            finally
            {
                _writer = null;
            }
        }
    }
}
