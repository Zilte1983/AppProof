using System.Collections.Concurrent;
using System.IO;
using AppProof.Models;

namespace AppProof.Services;

public sealed record ScanResult(List<PackageUpdateItem> Updates, List<PackagePinInfo> Pins);

public sealed record UpgradeOutcome(int ExitCode, string StatusText, bool Succeeded, bool RequiresReboot);

public sealed class WinGetService
{
    private const int ExitCodeSuccess = 0;
    private const int ExitCodeRebootRequired = 3010;

    private readonly IProcessRunner _processRunner;
    private readonly ConcurrentDictionary<string, PackageDetails> _detailsCache = new(StringComparer.OrdinalIgnoreCase);

    public WinGetService(IProcessRunner? processRunner = null)
    {
        _processRunner = processRunner ?? new ProcessRunner();
    }

    public async Task<ScanResult> ScanAsync(
        Action<string>? onLog = null,
        CancellationToken cancellationToken = default)
    {
        onLog?.Invoke("> winget upgrade --include-pinned --accept-source-agreements");
        var upgradeTask = _processRunner.RunAsync(
            "winget",
            ["upgrade", "--include-pinned", "--accept-source-agreements"],
            onOutputLine: onLog,
            killOnCancel: true,
            cancellationToken: cancellationToken);

        onLog?.Invoke("> winget pin list");
        var pinTask = _processRunner.RunAsync(
            "winget",
            ["pin", "list"],
            onOutputLine: onLog,
            killOnCancel: true,
            cancellationToken: cancellationToken);

        await Task.WhenAll(upgradeTask, pinTask).ConfigureAwait(false);

        var updates = WinGetOutputParser.ParseUpgradeOutput(upgradeTask.Result.StandardOutput);
        var pins = WinGetOutputParser.ParsePinListOutput(pinTask.Result.StandardOutput);

        var needsExportResolution = updates.Any(u => WinGetOutputParser.IsTruncatedId(u.Id))
            || pins.Any(p => WinGetOutputParser.IsTruncatedId(p.Id));

        if (needsExportResolution)
        {
            var exportedIds = await ExportInstalledPackageIdsAsync(onLog, cancellationToken).ConfigureAwait(false);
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
        onLog?.Invoke("> winget pin list");
        var result = await _processRunner.RunAsync(
            "winget",
            ["pin", "list"],
            onOutputLine: onLog,
            killOnCancel: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var pins = WinGetOutputParser.ParsePinListOutput(result.StandardOutput);

        if (pins.Any(p => WinGetOutputParser.IsTruncatedId(p.Id)))
        {
            var exportedIds = await ExportInstalledPackageIdsAsync(onLog, cancellationToken).ConfigureAwait(false);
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
            "--accept-source-agreements"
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

        return MapUpgradeOutcome(result.ExitCode);
    }

    public static UpgradeOutcome MapUpgradeOutcome(int exitCode) => exitCode switch
    {
        ExitCodeSuccess => new UpgradeOutcome(exitCode, "Bijgewerkt", Succeeded: true, RequiresReboot: false),
        ExitCodeRebootRequired => new UpgradeOutcome(exitCode, "Bijgewerkt (herstart later nodig)", Succeeded: true, RequiresReboot: true),
        _ => new UpgradeOutcome(exitCode, $"Mislukt (code {exitCode})", Succeeded: false, RequiresReboot: false)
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
                item.Status = $"Vastgepind ({item.PinSummary})";
            }
            else
            {
                item.IsPinned = false;
                item.PinType = PinType.None;
                item.PinnedVersion = string.Empty;
                if (item.Status.StartsWith("Vastgepind", StringComparison.OrdinalIgnoreCase))
                {
                    item.Status = "Beschikbaar";
                }
            }
        }
    }

    private async Task<List<string>> ExportInstalledPackageIdsAsync(
        Action<string>? onLog,
        CancellationToken cancellationToken)
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"appproof-export-{Guid.NewGuid():N}.json");
        try
        {
            string[] args = ["export", "-o", tempFile, "--accept-source-agreements"];
            onLog?.Invoke("> winget export (afgebroken Pakket-ID's aanvullen)");

            await _processRunner.RunAsync(
                "winget",
                args,
                onOutputLine: null,
                killOnCancel: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (!File.Exists(tempFile))
            {
                return [];
            }

            var json = await File.ReadAllTextAsync(tempFile, cancellationToken).ConfigureAwait(false);
            return WinGetOutputParser.ParseExportPackageIds(json);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            onLog?.Invoke($"Waarschuwing: kon afgebroken ID's niet aanvullen ({ex.Message})");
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
