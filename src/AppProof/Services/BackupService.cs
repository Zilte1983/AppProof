using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AppProof.Models;

namespace AppProof.Services;

public sealed partial class BackupService
{
    public const string DefaultAutoBackupFileName = "appproof-backup.json";
    public const string DefaultAutoChecklistFileName = "appproof-handmatig.txt";

    private const int ExitCodeSuccess = 0;
    private const int ExitCodeRebootRequired = 3010;
    private const int ExitCodeAlreadyInstalled = -1978335189; // 0x8A15002B
    private const int ExitCodeNoApplicableUpgrade = -1978335212; // 0x8A150014

    private static readonly JsonSerializerOptions WriteJsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly string[] SystemPackagePrefixes =
    [
        "Microsoft.UI.Xaml",
        "Microsoft.VCLibs",
        "Microsoft.VCRedist",
        "Microsoft.WindowsAppRuntime",
        "Microsoft.DirectX",
        "Microsoft.AppInstaller",
        "Microsoft.DesktopAppInstaller",
        "Microsoft.GameInput",
        "Microsoft.Edge",
        "Microsoft.OneDrive",
        "Microsoft.DotNet.Native",
        "Microsoft.NET.Native",
        "Microsoft.Services.Store",
        "Microsoft.WebMediaExtensions",
        "Microsoft.HEIFImageExtension",
        "Microsoft.VP9VideoExtensions",
        "Microsoft.WebpImageExtension",
        "Microsoft.RawImageExtension"
    ];

    private static readonly string[] DriverOrSystemNoiseKeywords =
    [
        "Windows Driver Package",
        "Application Compatibility Fix Database",
        "Compatibiliteitsverbeteringen voor Windows",
        "Update Health Tools",
        "GBT_",
        "Performance Library",
        "Storage Library",
        "Dynamic_Lighting",
        "RGB_Sync",
        "rgbMotherboard",
        "Microsoft Visual C++",
        "Microsoft .NET",
        "Windows SDK",
        "Windows Desktop Runtime",
        "Microsoft Windows Desktop Runtime",
        "Xbox Service",
        "Xbox Identity",
        "Xbox TCUI",
        "Microsoft Edge WebView2",
        "Microsoft Edge voor Game Bar",
        "Microsoft Engagement Framework",
        "Intel(R) ",
        "Realtek ",
        "Vulkan Run Time",
        "AV1 Video Extension",
        "HEIF-afbeeldingen",
        "MPEG-2-video",
        "HEVC-video",
        "VP9-video",
        "AVC-encoder",
        "Raw-afbeeldingsextensie",
        "WebP afbeeldingextensie",
        "Media-uitbreidingen voor het web",
        "Local Experience-pakket",
        "Store Experience Host",
        "Windows Web Experience Pack",
        "Widgets Platform Runtime",
        "WinAppRuntime.",
        "Windows Package Manager Source",
        "vs_CoreEditorFonts",
        "VLIBillboardTest",
        "OfficePushNotificationsUtility",
        "Microsoft.Office.ActionsServer"
    ];

    private static readonly HashSet<string> BuiltInWindowsAppNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Copilot",
        "Foto's",
        "Game Bar",
        "Game Speech Window",
        "Gameservices",
        "Hulp vragen",
        "Knipprogramma",
        "Microsoft Store",
        "Mobiele apparaten",
        "Paint",
        "Quick Assist",
        "Telefoonkoppeling",
        "Windows Camera",
        "Windows Fotoviewer",
        "Windows Kladblok",
        "Windows Mediaspeler",
        "Windows Rekenmachine",
        "Windows-beveiliging",
        "Windows-geluidsrecorder",
        "Windows-klok"
    };

    private static readonly HashSet<string> GenericPackageSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "app",
        "cli",
        "client",
        "core",
        "desktop",
        "driver",
        "runtime",
        "sdk",
        "setup",
        "tool",
        "tools",
        "x64",
        "x86",
        "arm64"
    };

    private readonly IProcessRunner _processRunner;

    public BackupService(IProcessRunner? processRunner = null)
    {
        _processRunner = processRunner ?? new ProcessRunner();
    }

    public async Task<BackupScanResult> ScanInstalledAppsAsync(
        bool includeVersions = false,
        Action<string>? onLog = null,
        CancellationToken cancellationToken = default)
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"appproof-backup-scan-{Guid.NewGuid():N}.json");
        try
        {
            var args = new List<string> { "export", "-o", tempFile, "--accept-source-agreements", "--disable-interactivity" };
            if (includeVersions)
            {
                args.Add("--include-versions");
            }

            onLog?.Invoke($"> winget {string.Join(" ", args.Select(a => a == tempFile ? "\"<temp.json>\"" : a))}");
            var result = await _processRunner.RunAsync(
                "winget",
                args,
                onOutputLine: onLog,
                killOnCancel: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            var packages = new List<BackupPackageItem>();
            string? sourceArgument = null;
            string? sourceIdentifier = null;
            string? sourceType = null;

            if (File.Exists(tempFile))
            {
                var json = await File.ReadAllTextAsync(tempFile, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
                var parsed = ParseBackupJson(json);
                packages = parsed.WinGetPackages;
                sourceArgument = parsed.SourceArgument;
                sourceIdentifier = parsed.SourceIdentifier;
                sourceType = parsed.SourceType;
            }

            var combinedOutput = string.Join(Environment.NewLine, result.StandardOutput, result.StandardError);
            var manualApps = ExcludeAppsCoveredByWinGet(ParseSkippedManualApps(combinedOutput), packages);

            return new BackupScanResult(
                packages,
                manualApps,
                DateTimeOffset.Now,
                sourceArgument,
                sourceIdentifier,
                sourceType);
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
                // Best-effort cleanup of temp file.
            }
        }
    }

    public static BackupScanResult ParseBackupJson(string json)
    {
        var packages = new List<BackupPackageItem>();
        var manualApps = new List<ManualAppEntry>();
        var seenPackageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenManualNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? sourceArgument = null;
        string? sourceIdentifier = null;
        string? sourceType = null;
        var creationDate = DateTimeOffset.Now;

        if (string.IsNullOrWhiteSpace(json))
        {
            return new BackupScanResult(packages, manualApps, creationDate);
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("CreationDate", out var creationEl)
            && creationEl.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(creationEl.GetString(), out var parsedDate))
        {
            creationDate = parsedDate;
        }

        if (root.TryGetProperty("Sources", out var sourcesEl) && sourcesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var source in sourcesEl.EnumerateArray())
            {
                var sourceName = "winget";
                if (source.TryGetProperty("SourceDetails", out var detailsEl) && detailsEl.ValueKind == JsonValueKind.Object)
                {
                    if (detailsEl.TryGetProperty("Name", out var nameEl) && !string.IsNullOrWhiteSpace(nameEl.GetString()))
                    {
                        sourceName = nameEl.GetString()!.Trim();
                    }

                    if (sourceArgument is null && detailsEl.TryGetProperty("Argument", out var argEl))
                    {
                        sourceArgument = argEl.GetString();
                    }

                    if (sourceIdentifier is null && detailsEl.TryGetProperty("Identifier", out var idEl))
                    {
                        sourceIdentifier = idEl.GetString();
                    }

                    if (sourceType is null && detailsEl.TryGetProperty("Type", out var typeEl))
                    {
                        sourceType = typeEl.GetString();
                    }
                }

                if (!source.TryGetProperty("Packages", out var packagesEl) || packagesEl.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var pkg in packagesEl.EnumerateArray())
                {
                    if (!pkg.TryGetProperty("PackageIdentifier", out var idProp))
                    {
                        continue;
                    }

                    var id = idProp.GetString()?.Trim();
                    if (string.IsNullOrWhiteSpace(id) || !seenPackageIds.Add(id))
                    {
                        continue;
                    }

                    var version = pkg.TryGetProperty("Version", out var verProp)
                        ? verProp.GetString()?.Trim() ?? string.Empty
                        : string.Empty;

                    var isSystem = IsLikelySystemOrRuntimePackage(id);
                    packages.Add(new BackupPackageItem
                    {
                        PackageIdentifier = id,
                        Source = sourceName,
                        Version = version,
                        IsSystemComponent = isSystem,
                        IsSelected = !isSystem,
                        Status = Loc.Get("Backup_ItemReady")
                    });
                }
            }
        }

        if (root.TryGetProperty("AppProofManualApps", out var manualEl) && manualEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in manualEl.EnumerateArray())
            {
                string? name = null;
                var reason = Loc.Get("Backup_ReasonNotInWinGet");

                if (entry.ValueKind == JsonValueKind.String)
                {
                    name = entry.GetString()?.Trim();
                }
                else if (entry.ValueKind == JsonValueKind.Object)
                {
                    if (entry.TryGetProperty("Name", out var nEl))
                    {
                        name = nEl.GetString()?.Trim();
                    }

                    if (entry.TryGetProperty("Reason", out var rEl) && !string.IsNullOrWhiteSpace(rEl.GetString()))
                    {
                        reason = rEl.GetString()!.Trim();
                    }
                }

                if (string.IsNullOrWhiteSpace(name) || !seenManualNames.Add(name))
                {
                    continue;
                }

                manualApps.Add(new ManualAppEntry
                {
                    Name = name,
                    Reason = reason,
                    IsSystemOrDriverNoise = IsLikelyDriverOrSystemNoise(name)
                });
            }
        }

        packages.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.PackageIdentifier, b.PackageIdentifier));
        manualApps = ExcludeAppsCoveredByWinGet(manualApps, packages);
        manualApps.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));

        return new BackupScanResult(packages, manualApps, creationDate, sourceArgument, sourceIdentifier, sourceType);
    }

    public static List<ManualAppEntry> ParseSkippedManualApps(string wingetExportOutput)
    {
        var entries = new List<ManualAppEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(wingetExportOutput))
        {
            return entries;
        }

        var lines = wingetExportOutput.Replace("\r\n", "\n").Split('\n');
        foreach (var rawLine in lines)
        {
            var cleaned = rawLine.Contains('\r') ? rawLine.Split('\r')[^1].Trim() : rawLine.Trim();
            if (string.IsNullOrWhiteSpace(cleaned))
            {
                continue;
            }

            var match = SkippedPackageRegex().Match(cleaned);
            if (!match.Success)
            {
                continue;
            }

            var appName = match.Groups["name"].Value.Trim();
            if (string.IsNullOrWhiteSpace(appName) || !seen.Add(appName))
            {
                continue;
            }

            entries.Add(new ManualAppEntry
            {
                Name = appName,
                Reason = Loc.Get("Backup_ReasonNotInWinGet"),
                IsSystemOrDriverNoise = IsLikelyDriverOrSystemNoise(appName)
            });
        }

        entries.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        return entries;
    }

    public static List<ManualAppEntry> ExcludeAppsCoveredByWinGet(
        IEnumerable<ManualAppEntry> manualApps,
        IEnumerable<BackupPackageItem> wingetPackages)
    {
        var packageIds = wingetPackages
            .Select(p => p.PackageIdentifier?.Trim())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Cast<string>()
            .ToList();

        if (packageIds.Count == 0)
        {
            return manualApps.ToList();
        }

        return manualApps
            .Where(entry => !IsCoveredByAnyWinGetPackage(entry.Name, packageIds))
            .ToList();
    }

    public static bool IsCoveredByAnyWinGetPackage(string manualAppName, IEnumerable<string> wingetPackageIds)
    {
        if (string.IsNullOrWhiteSpace(manualAppName))
        {
            return false;
        }

        var trimmed = manualAppName.Trim();
        var withoutTrailingVersion = TrailingVersionSuffixRegex().Replace(trimmed, string.Empty).Trim();
        var compactManual = NormalizeComparableToken(withoutTrailingVersion);

        foreach (var id in wingetPackageIds)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            // 1. Exact PackageIdentifier or "<PackageIdentifier> <version...>" (very common in winget export stderr/stdout)
            if (trimmed.Equals(id, StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith(id + " ", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // 2. Match publisher+product or product segment (e.g. "Zed" <-> "ZedIndustries.Zed", "Microsoft Edge" <-> "Microsoft.Edge")
            var segments = id.Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 2)
            {
                continue;
            }

            var publisher = segments[0];
            var product = segments[^1];

            // Skip numeric version/arch tails like "OpenJS.NodeJS.24" -> use "NodeJS"
            if (segments.Length >= 3 && IsVersionOrArchSegment(product))
            {
                product = segments[^2];
            }

            if (product.Length >= 3 && !IsVersionOrArchSegment(product) && !GenericPackageSegments.Contains(product))
            {
                if (withoutTrailingVersion.Equals(product, StringComparison.OrdinalIgnoreCase)
                    || compactManual.Equals(NormalizeComparableToken(product), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                var publisherAndProduct = $"{publisher} {product}";
                if (withoutTrailingVersion.Equals(publisherAndProduct, StringComparison.OrdinalIgnoreCase)
                    || compactManual.Equals(NormalizeComparableToken(publisherAndProduct), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static bool IsLikelySystemOrRuntimePackage(string packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId))
        {
            return false;
        }

        return SystemPackagePrefixes.Any(prefix =>
            packageId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsLikelyDriverOrSystemNoise(string appName)
    {
        if (string.IsNullOrWhiteSpace(appName))
        {
            return false;
        }

        var trimmed = appName.Trim();
        if (BuiltInWindowsAppNames.Contains(trimmed))
        {
            return true;
        }

        return DriverOrSystemNoiseKeywords.Any(keyword =>
            trimmed.Contains(keyword, StringComparison.OrdinalIgnoreCase));
    }

    public static void SaveBackupFile(
        string filePath,
        IEnumerable<BackupPackageItem> packages,
        IEnumerable<ManualAppEntry> manualApps,
        bool includeVersions,
        string? sourceArgument = null,
        string? sourceIdentifier = null,
        string? sourceType = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var packageList = packages
            .Where(p => !string.IsNullOrWhiteSpace(p.PackageIdentifier))
            .ToList();

        var groupedBySource = packageList
            .GroupBy(p => string.IsNullOrWhiteSpace(p.Source) ? "winget" : p.Source, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var isDefaultWinGet = string.Equals(group.Key, "winget", StringComparison.OrdinalIgnoreCase);
                return new Dictionary<string, object?>
                {
                    ["Packages"] = group
                        .OrderBy(p => p.PackageIdentifier, StringComparer.OrdinalIgnoreCase)
                        .Select(p =>
                        {
                            var entry = new Dictionary<string, string>
                            {
                                ["PackageIdentifier"] = p.PackageIdentifier
                            };
                            if (includeVersions && !string.IsNullOrWhiteSpace(p.Version))
                            {
                                entry["Version"] = p.Version;
                            }

                            return entry;
                        })
                        .ToList(),
                    ["SourceDetails"] = new Dictionary<string, string>
                    {
                        ["Argument"] = isDefaultWinGet
                            ? (sourceArgument ?? "https://cdn.winget.microsoft.com/cache")
                            : string.Empty,
                        ["Identifier"] = isDefaultWinGet
                            ? (sourceIdentifier ?? "Microsoft.Winget.Source_8wekyb3d8bbwe")
                            : group.Key,
                        ["Name"] = group.Key,
                        ["Type"] = isDefaultWinGet
                            ? (sourceType ?? "Microsoft.PreIndexed.Package")
                            : "Microsoft.PreIndexed.Package"
                    }
                };
            })
            .ToList();

        var manualList = ExcludeAppsCoveredByWinGet(manualApps, packageList)
            .Where(m => !string.IsNullOrWhiteSpace(m.Name))
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Select(m => new Dictionary<string, string>
            {
                ["Name"] = m.Name,
                ["Reason"] = m.Reason
            })
            .ToList();

        var payload = new Dictionary<string, object?>
        {
            ["$schema"] = "https://aka.ms/winget-packages.schema.2.0.json",
            ["CreationDate"] = DateTimeOffset.Now.ToString("O"),
            ["Sources"] = groupedBySource,
            ["AppProofManualApps"] = manualList
        };

        var json = JsonSerializer.Serialize(payload, WriteJsonOptions);

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = filePath + ".tmp";
        File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tempPath, filePath, overwrite: true);
    }

    public async Task<(string JsonPath, string ChecklistPath, int PackageCount, int ManualCount)> RunAutoBackupToFolderAsync(
        string folderPath,
        bool includeVersions = false,
        bool hideSystemComponents = true,
        Action<string>? onLog = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);

        var scan = await ScanInstalledAppsAsync(
            includeVersions: true,
            onLog: onLog,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var packagesToSave = hideSystemComponents
            ? scan.WinGetPackages.Where(p => !p.IsSystemComponent).ToList()
            : scan.WinGetPackages.ToList();

        var readableManualApps = scan.ManualApps
            .Where(m => !m.IsSystemOrDriverNoise)
            .ToList();

        Directory.CreateDirectory(folderPath);

        var jsonPath = Path.Combine(folderPath, DefaultAutoBackupFileName);
        SaveBackupFile(
            jsonPath,
            packagesToSave,
            scan.ManualApps,
            includeVersions: includeVersions,
            sourceArgument: scan.SourceArgument,
            sourceIdentifier: scan.SourceIdentifier,
            sourceType: scan.SourceType);

        var checklistPath = Path.Combine(folderPath, DefaultAutoChecklistFileName);
        var checklistTempPath = checklistPath + ".tmp";
        var checklistText = BuildManualChecklistText(readableManualApps, scan.ScannedAt);
        await File.WriteAllTextAsync(
            checklistTempPath,
            checklistText,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            cancellationToken).ConfigureAwait(false);
        File.Move(checklistTempPath, checklistPath, overwrite: true);

        return (jsonPath, checklistPath, packagesToSave.Count, readableManualApps.Count);
    }

    public static BackupScanResult LoadBackupFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var json = File.ReadAllText(filePath, Encoding.UTF8);
        return ParseBackupJson(json);
    }

    public static string BuildManualChecklistText(IEnumerable<ManualAppEntry> manualApps, DateTimeOffset createdAt)
    {
        var items = manualApps
            .Where(m => !string.IsNullOrWhiteSpace(m.Name))
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine(Loc.Format("Backup_ChecklistDocTitle", createdAt.ToLocalTime().ToString("dd-MM-yyyy HH:mm", Loc.CurrentCulture)));
        sb.AppendLine(Loc.Get("Backup_ChecklistDocSubtitle"));
        sb.AppendLine();

        if (items.Count == 0)
        {
            sb.AppendLine(Loc.Get("Backup_ChecklistDocEmpty"));
        }
        else
        {
            foreach (var item in items)
            {
                sb.AppendLine($"[ ] {item.Name}");
            }
        }

        return sb.ToString();
    }

    public async Task<BackupInstallOutcome> InstallPackageFromBackupAsync(
        BackupPackageItem item,
        bool useSavedVersion,
        Action<string>? onLog = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        var args = new List<string>
        {
            "install",
            "--id", item.PackageIdentifier,
            "--exact"
        };

        if (useSavedVersion && !string.IsNullOrWhiteSpace(item.Version))
        {
            args.Add("--version");
            args.Add(item.Version);
        }

        args.AddRange(
        [
            "--silent",
            "--disable-interactivity",
            "--accept-package-agreements",
            "--accept-source-agreements"
        ]);

        onLog?.Invoke($"> winget {string.Join(" ", args)}");
        var result = await _processRunner.RunAsync(
            "winget",
            args,
            onOutputLine: onLog,
            killOnCancel: false,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (result.ExitCode == ExitCodeSuccess)
        {
            return new BackupInstallOutcome(0, Loc.Get("Backup_BadgeInstalled"), Succeeded: true, AlreadyInstalled: false, RequiresReboot: false);
        }

        if (result.ExitCode == ExitCodeRebootRequired)
        {
            return new BackupInstallOutcome(ExitCodeRebootRequired, Loc.Get("Status_RebootNeededBadge"), Succeeded: true, AlreadyInstalled: false, RequiresReboot: true);
        }

        var combined = string.Join(Environment.NewLine, result.StandardOutput, result.StandardError);
        if (result.ExitCode == ExitCodeAlreadyInstalled
            || result.ExitCode == ExitCodeNoApplicableUpgrade
            || combined.Contains("already installed", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("al geïnstalleerd", StringComparison.OrdinalIgnoreCase))
        {
            return new BackupInstallOutcome(result.ExitCode, Loc.Get("Backup_BadgeAlreadyInstalled"), Succeeded: true, AlreadyInstalled: true, RequiresReboot: false);
        }

        var errorSummary = WinGetOutputParser.ExtractErrorSummary(result.StandardOutput, result.StandardError, result.ExitCode);
        return new BackupInstallOutcome(result.ExitCode, Loc.Format("Status_FailedParen", result.ExitCode), Succeeded: false, AlreadyInstalled: false, RequiresReboot: false, ErrorSummary: errorSummary);
    }

    private static bool IsVersionOrArchSegment(string segment)
    {
        if (GenericPackageSegments.Contains(segment))
        {
            return true;
        }

        return segment.All(c => char.IsDigit(c) || c == '+' || c == '-' || c == '_');
    }

    private static string NormalizeComparableToken(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.ToString();
    }

    [GeneratedRegex(@"^(?:Installed package is not available from any source|Ge[iï]nstalleerd pakket is niet beschikbaar(?: vanuit een bron)?):\s*(?<name>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex SkippedPackageRegex();

    [GeneratedRegex(@"\s+(?:v(?:ersie|ersion)?\s*)?\d+(?:\.\d+)*\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingVersionSuffixRegex();
}
