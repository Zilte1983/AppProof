using System.Collections.Concurrent;
using System.IO;
using AppProof.Models;

namespace AppProof.Services;

public sealed record ScanResult(List<PackageUpdateItem> Updates, List<PackagePinInfo> Pins);

public sealed record UpgradeOutcome(
    int ExitCode,
    string StatusText,
    bool Succeeded,
    bool RequiresReboot,
    string? ErrorSummary = null);

public sealed record RollbackOutcome(
    int ExitCode,
    string StatusText,
    bool Succeeded,
    bool RequiresReboot,
    bool UninstallSucceeded,
    string? ErrorSummary = null);

public sealed class WinGetService
{
    private const int ExitCodeSuccess = 0;
    private const int ExitCodeRebootRequired = 3010;
    private static readonly TimeSpan ExportIdResolutionTimeout = TimeSpan.FromSeconds(45);

    private readonly IProcessRunner _processRunner;
    private readonly ConcurrentDictionary<string, PackageDetails> _detailsCache = new(StringComparer.OrdinalIgnoreCase);
    private List<string>? _cachedExportedIds;

    public WinGetService(IProcessRunner? processRunner = null)
    {
        _processRunner = processRunner ?? new ProcessRunner();
    }

    public async Task<ScanResult> ScanAsync(
        Action<string>? onLog = null,
        CancellationToken cancellationToken = default)
    {
        // Run winget upgrade FIRST (with --accept-source-agreements and --disable-interactivity)
        // before winget pin list so Windows 10 first-run source agreements or SQLite source cache
        // refreshes can never cause pin list to hang in parallel.
        string[] upgradeArgs = ["upgrade", "--include-pinned", "--accept-source-agreements", "--disable-interactivity"];
        onLog?.Invoke($"> winget {FormatCommandForLog(upgradeArgs)}");
        var upgradeResult = await _processRunner.RunAsync(
            "winget",
            upgradeArgs,
            onOutputLine: onLog,
            killOnCancel: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        string[] pinArgs = ["pin", "list", "--disable-interactivity"];
        onLog?.Invoke($"> winget {FormatCommandForLog(pinArgs)}");
        var pinResult = await _processRunner.RunAsync(
            "winget",
            pinArgs,
            onOutputLine: onLog,
            killOnCancel: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var updates = WinGetOutputParser.ParseUpgradeOutput(upgradeResult.StandardOutput);
        var pins = WinGetOutputParser.ParsePinListOutput(pinResult.StandardOutput);

        var needsExportResolution = updates.Any(u => WinGetOutputParser.IsTruncatedId(u.Id))
            || pins.Any(p => WinGetOutputParser.IsTruncatedId(p.Id));

        if (needsExportResolution)
        {
            var exportedIds = await GetOrExportInstalledPackageIdsAsync(forceRefresh: true, onLog, cancellationToken).ConfigureAwait(false);
            if (exportedIds.Count > 0)
            {
                foreach (var item in updates)
                {
                    if (WinGetOutputParser.IsTruncatedId(item.Id))
                    {
                        item.Id = WinGetOutputParser.ResolveTruncatedId(item.Id, exportedIds);
                    }
                }

                foreach (var pin in pins)
                {
                    if (WinGetOutputParser.IsTruncatedId(pin.Id))
                    {
                        pin.Id = WinGetOutputParser.ResolveTruncatedId(pin.Id, exportedIds);
                    }
                }
            }
        }

        ApplyPinsToUpdates(updates, pins);

        return new ScanResult(updates, pins);
    }

    public async Task<List<PackagePinInfo>> GetPinsAsync(
        Action<string>? onLog = null,
        CancellationToken cancellationToken = default)
    {
        string[] pinArgs = ["pin", "list", "--disable-interactivity"];
        onLog?.Invoke($"> winget {FormatCommandForLog(pinArgs)}");
        var result = await _processRunner.RunAsync(
            "winget",
            pinArgs,
            onOutputLine: onLog,
            killOnCancel: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var pins = WinGetOutputParser.ParsePinListOutput(result.StandardOutput);

        if (pins.Any(p => WinGetOutputParser.IsTruncatedId(p.Id)))
        {
            var exportedIds = await GetOrExportInstalledPackageIdsAsync(forceRefresh: false, onLog, cancellationToken).ConfigureAwait(false);
            if (exportedIds.Count > 0)
            {
                foreach (var pin in pins)
                {
                    if (WinGetOutputParser.IsTruncatedId(pin.Id))
                    {
                        pin.Id = WinGetOutputParser.ResolveTruncatedId(pin.Id, exportedIds);
                    }
                }
            }
        }

        return pins;
    }

    public async Task<bool> AddPinAsync(
        string packageId,
        bool blocking = false,
        string? versionMask = null,
        Action<string>? onLog = null,
        CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "pin", "add", "--id", packageId, "--exact", "--force" };
        if (blocking)
        {
            args.Add("--blocking");
        }
        else if (!string.IsNullOrWhiteSpace(versionMask))
        {
            args.Add("--version");
            args.Add(versionMask);
        }

        args.Add("--disable-interactivity");

        onLog?.Invoke($"> winget {FormatCommandForLog(args)}");
        var result = await _processRunner.RunAsync(
            "winget",
            args,
            onOutputLine: onLog,
            killOnCancel: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return result.ExitCode == ExitCodeSuccess;
    }

    public async Task<bool> RemovePinAsync(
        string packageId,
        Action<string>? onLog = null,
        CancellationToken cancellationToken = default)
    {
        string[] args = ["pin", "remove", "--id", packageId, "--exact", "--disable-interactivity"];
        onLog?.Invoke($"> winget {FormatCommandForLog(args)}");

        var result = await _processRunner.RunAsync(
            "winget",
            args,
            onOutputLine: onLog,
            killOnCancel: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return result.ExitCode == ExitCodeSuccess;
    }

    public async Task<PackageDetails> GetPackageDetailsAsync(
        string packageId,
        string version,
        Action<string>? onLog = null,
        CancellationToken cancellationToken = default)
    {
        var cacheKey = $"{packageId}|{version}";
        if (_detailsCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        string[] args =
        [
            "show",
            "--id", packageId,
            "--version", version,
            "--exact",
            "--accept-source-agreements",
            "--disable-interactivity"
        ];

        onLog?.Invoke($"> winget {FormatCommandForLog(args)}");
        var result = await _processRunner.RunAsync(
            "winget",
            args,
            onOutputLine: null,
            killOnCancel: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var details = WinGetOutputParser.ParseShowOutput(packageId, version, result.StandardOutput);
        if (result.ExitCode == ExitCodeSuccess)
        {
            _detailsCache[cacheKey] = details;
        }

        return details;
    }

    public async Task<List<string>> GetAvailableVersionsAsync(
        string packageId,
        Action<string>? onLog = null,
        CancellationToken cancellationToken = default)
    {
        string[] args =
        [
            "show",
            "--id", packageId,
            "--exact",
            "--versions",
            "--accept-source-agreements",
            "--disable-interactivity"
        ];

        onLog?.Invoke($"> winget {FormatCommandForLog(args)}");
        var result = await _processRunner.RunAsync(
            "winget",
            args,
            onOutputLine: null,
            killOnCancel: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return WinGetOutputParser.ParseShowVersionsOutput(result.StandardOutput);
    }

    public async Task<UpgradeOutcome> UpgradePackageAsync(
        string packageId,
        Action<string>? onLog = null,
        CancellationToken cancellationToken = default)
    {
        // Deliberately NO --allow-reboot to suppress unwanted system restarts.
        string[] args =
        [
            "upgrade",
            "--id", packageId,
            "--exact",
            "--silent",
            "--disable-interactivity",
            "--accept-package-agreements",
            "--accept-source-agreements"
        ];

        onLog?.Invoke($"> winget {FormatCommandForLog(args)}");
        var result = await _processRunner.RunAsync(
            "winget",
            args,
            onOutputLine: onLog,
            killOnCancel: false,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var outcome = MapUpgradeOutcome(result.ExitCode);
        if (outcome.Succeeded)
        {
            return outcome;
        }

        var errorSummary = WinGetOutputParser.ExtractErrorSummary(result.StandardOutput, result.StandardError, result.ExitCode);
        return outcome with { ErrorSummary = errorSummary };
    }

    public async Task<RollbackOutcome> RollbackPackageAsync(
        string packageId,
        string targetVersion,
        Action<string>? onLog = null,
        CancellationToken cancellationToken = default)
    {
        // Step 1: Uninstall current version (never pass --accept-package-agreements to winget uninstall,
        // and never use --allow-downgrade which does not exist in WinGet).
        string[] uninstallArgs =
        [
            "uninstall",
            "--id", packageId,
            "--exact",
            "--silent",
            "--disable-interactivity",
            "--accept-source-agreements"
        ];

        onLog?.Invoke($"> winget {FormatCommandForLog(uninstallArgs)}");
        var uninstallResult = await _processRunner.RunAsync(
            "winget",
            uninstallArgs,
            onOutputLine: onLog,
            killOnCancel: false,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var uninstallSucceeded = uninstallResult.ExitCode is ExitCodeSuccess or ExitCodeRebootRequired;
        var uninstallReboot = uninstallResult.ExitCode == ExitCodeRebootRequired;

        if (!uninstallSucceeded)
        {
            var reason = WinGetOutputParser.ExtractErrorSummary(
                uninstallResult.StandardOutput,
                uninstallResult.StandardError,
                uninstallResult.ExitCode);

            return new RollbackOutcome(
                ExitCode: uninstallResult.ExitCode,
                StatusText: Loc.Format("WinGet_UninstallFailedStatus", uninstallResult.ExitCode),
                Succeeded: false,
                RequiresReboot: false,
                UninstallSucceeded: false,
                ErrorSummary: Loc.Format("WinGet_UninstallFailedError", reason));
        }

        // Step 2: Install exact matched previous version.
        string[] installArgs =
        [
            "install",
            "--id", packageId,
            "--exact",
            "--version", targetVersion,
            "--silent",
            "--disable-interactivity",
            "--accept-package-agreements",
            "--accept-source-agreements"
        ];

        onLog?.Invoke($"> winget {FormatCommandForLog(installArgs)}");
        var installResult = await _processRunner.RunAsync(
            "winget",
            installArgs,
            onOutputLine: onLog,
            killOnCancel: false,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var installSucceeded = installResult.ExitCode is ExitCodeSuccess or ExitCodeRebootRequired;
        var requiresReboot = uninstallReboot || installResult.ExitCode == ExitCodeRebootRequired;

        if (!installSucceeded)
        {
            var reason = WinGetOutputParser.ExtractErrorSummary(
                installResult.StandardOutput,
                installResult.StandardError,
                installResult.ExitCode);

            return new RollbackOutcome(
                ExitCode: installResult.ExitCode,
                StatusText: Loc.Format("WinGet_ReinstallFailedStatus", installResult.ExitCode),
                Succeeded: false,
                RequiresReboot: requiresReboot,
                UninstallSucceeded: true,
                ErrorSummary: Loc.Format("WinGet_ReinstallFailedError", targetVersion, reason));
        }

        return new RollbackOutcome(
            ExitCode: installResult.ExitCode,
            StatusText: requiresReboot ? Loc.Get("WinGet_RolledBackReboot") : Loc.Get("WinGet_RolledBack"),
            Succeeded: true,
            RequiresReboot: requiresReboot,
            UninstallSucceeded: true,
            ErrorSummary: null);
    }

    public static UpgradeOutcome MapUpgradeOutcome(int exitCode) => exitCode switch
    {
        ExitCodeSuccess => new UpgradeOutcome(exitCode, Loc.Get("Status_Updated"), Succeeded: true, RequiresReboot: false),
        ExitCodeRebootRequired => new UpgradeOutcome(exitCode, Loc.Get("Status_UpdatedRebootNeeded"), Succeeded: true, RequiresReboot: true),
        _ => new UpgradeOutcome(exitCode, Loc.Format("Status_FailedCode", exitCode), Succeeded: false, RequiresReboot: false)
    };

    public static void ApplyPinsToUpdates(IReadOnlyList<PackageUpdateItem> updates, IReadOnlyList<PackagePinInfo> pins)
    {
        var pinLookup = new Dictionary<string, PackagePinInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var pin in pins)
        {
            pinLookup[pin.Id] = pin;
        }

        foreach (var item in updates)
        {
            if (pinLookup.TryGetValue(item.Id, out var pin))
            {
                item.PinType = pin.PinType;
                item.PinnedVersion = pin.PinnedVersion;
                item.IsPinned = true;
                if (item.IsUpdateBlockedByPin)
                {
                    item.Status = Loc.Format("Status_PinnedFormat", item.PinSummary);
                }
                else if (IsPinnedStatus(item))
                {
                    item.Status = Loc.Get("Status_Available");
                }
            }
            else
            {
                item.IsPinned = false;
                item.PinType = PinType.None;
                item.PinnedVersion = string.Empty;
                if (IsPinnedStatus(item))
                {
                    item.Status = Loc.Get("Status_Available");
                }
            }
        }
    }

    private static bool IsPinnedStatus(PackageUpdateItem item)
        => item.RowVisualState == PackageRowVisualState.Pinned
            || item.Status.StartsWith("Vastgepind", StringComparison.OrdinalIgnoreCase)
            || item.Status.StartsWith("Pinned", StringComparison.OrdinalIgnoreCase)
            || item.Status.StartsWith(Loc.Get("Status_PinnedPrefix"), StringComparison.OrdinalIgnoreCase);

    private async Task<List<string>> GetOrExportInstalledPackageIdsAsync(
        bool forceRefresh,
        Action<string>? onLog,
        CancellationToken cancellationToken)
    {
        if (!forceRefresh && _cachedExportedIds is { Count: > 0 } cached)
        {
            return cached;
        }

        var exported = await ExportInstalledPackageIdsAsync(onLog, cancellationToken).ConfigureAwait(false);
        if (exported.Count > 0)
        {
            _cachedExportedIds = exported;
        }

        return exported;
    }

    private async Task<List<string>> ExportInstalledPackageIdsAsync(
        Action<string>? onLog,
        CancellationToken cancellationToken)
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"appproof-export-{Guid.NewGuid():N}.json");
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(ExportIdResolutionTimeout);

        try
        {
            string[] args = ["export", "-o", tempFile, "--accept-source-agreements", "--disable-interactivity"];
            onLog?.Invoke(Loc.Get("WinGet_ExportLog"));

            await _processRunner.RunAsync(
                "winget",
                args,
                onOutputLine: null,
                killOnCancel: true,
                cancellationToken: timeoutCts.Token).ConfigureAwait(false);

            if (!File.Exists(tempFile))
            {
                return [];
            }

            var json = await File.ReadAllTextAsync(tempFile, timeoutCts.Token).ConfigureAwait(false);
            return WinGetOutputParser.ParseExportPackageIds(json);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            onLog?.Invoke(Loc.Get("WinGet_ExportTimeoutWarning"));
            return [];
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            onLog?.Invoke(Loc.Format("WinGet_ExportErrorWarning", ex.Message));
            return [];
        }
        finally
        {
            try
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
            catch
            {
                // Ignore cleanup failure for temp file.
            }
        }
    }

    private static string FormatCommandForLog(IEnumerable<string> args)
        => string.Join(' ', args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
}
