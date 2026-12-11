using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using AppProof.Models;

namespace AppProof.Services;

public sealed partial class AppUpdateService
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/Zilte1983/AppProof/releases/latest";
    public const string ReleasesPageUrl = "https://github.com/Zilte1983/AppProof/releases";
    public static readonly TimeSpan AutoCheckInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan VersionCheckTimeout = TimeSpan.FromSeconds(15);
    private const long StandaloneExeSizeThresholdBytes = 40L * 1024L * 1024L;

    private static readonly HashSet<string> TrustedGitHubHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "github.com",
        "api.github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com"
    };

    private readonly HttpClient _httpClient;
    private readonly Func<string?> _processPathProvider;
    private readonly Func<string> _currentVersionProvider;
    private readonly Action<ProcessStartInfo> _processStarter;
    private readonly Func<string> _downloadsFolderProvider;

    public AppUpdateService(
        HttpClient? httpClient = null,
        Func<string?>? processPathProvider = null,
        Func<string>? currentVersionProvider = null,
        Action<ProcessStartInfo>? processStarter = null,
        Func<string>? downloadsFolderProvider = null)
    {
        _httpClient = httpClient ?? CreateDefaultHttpClient();
        _processPathProvider = processPathProvider ?? (() => Environment.ProcessPath);
        _currentVersionProvider = currentVersionProvider ?? GetAssemblyVersion;
        _processStarter = processStarter ?? StartProcess;
        _downloadsFolderProvider = downloadsFolderProvider ?? GetDefaultDownloadsFolder;
    }

    public string GetCurrentVersion()
    {
        var raw = _currentVersionProvider();
        return NormalizeVersionString(raw) ?? "1.0.0";
    }

    public AppInstallMode DetectInstallMode(string? processPath = null)
    {
        var path = processPath ?? _processPathProvider();
        if (string.IsNullOrWhiteSpace(path))
        {
            return AppInstallMode.Portable;
        }

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory) && File.Exists(Path.Combine(directory, "unins000.exe")))
        {
            return AppInstallMode.Installed;
        }

        if (IsInsideDirectory(fullPath, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)) ||
            IsInsideDirectory(fullPath, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)))
        {
            return AppInstallMode.Installed;
        }

        return AppInstallMode.Portable;
    }

    public bool IsStandalonePortableProcess(string? processPath = null)
    {
        var path = processPath ?? _processPathProvider();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }

        try
        {
            return new FileInfo(path).Length >= StandaloneExeSizeThresholdBytes;
        }
        catch
        {
            return false;
        }
    }

    public static bool ShouldRunAutomaticCheck(AppSettings settings, DateTimeOffset nowUtc)
    {
        if (!settings.AutoCheckAppUpdates)
        {
            return false;
        }

        if (settings.LastAppUpdateCheckUtc is null)
        {
            return true;
        }

        return (nowUtc - settings.LastAppUpdateCheckUtc.Value) >= AutoCheckInterval;
    }

    public static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        var plusIndex = trimmed.IndexOf('+');
        if (plusIndex >= 0)
        {
            trimmed = trimmed[..plusIndex];
        }

        // Ignore prerelease tags such as 1.1.0-beta.1 or 1.1.0-rc1.
        if (trimmed.Contains('-', StringComparison.Ordinal))
        {
            return false;
        }

        var parts = trimmed.Split('.', StringSplitOptions.None);
        if (parts.Length is < 2 or > 4)
        {
            return false;
        }

        var numbers = new int[4];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed < 0)
            {
                return false;
            }

            numbers[i] = parsed;
        }

        version = new Version(numbers[0], numbers[1], numbers[2], numbers[3]);
        return true;
    }

    public static bool IsNewerVersion(string currentVersion, string candidateVersion)
    {
        return TryParseVersion(currentVersion, out var current)
            && TryParseVersion(candidateVersion, out var candidate)
            && candidate > current;
    }

    public static bool IsTrustedGitHubUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort)
        {
            return false;
        }

        return TrustedGitHubHosts.Contains(uri.Host);
    }

    public static AppUpdateInfo? ParseReleaseJson(string json, string currentVersion)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (GetOptionalBool(root, "draft") || GetOptionalBool(root, "prerelease"))
        {
            return null;
        }

        var rawTag = GetOptionalString(root, "tag_name");
        if (!TryParseVersion(rawTag, out _))
        {
            return null;
        }

        var normalizedLatest = NormalizeVersionString(rawTag) ?? rawTag!.TrimStart('v', 'V');
        var normalizedCurrent = NormalizeVersionString(currentVersion) ?? "1.0.0";
        var htmlUrl = GetOptionalString(root, "html_url");
        var releaseUrl = IsTrustedGitHubUrl(htmlUrl) ? htmlUrl!.Trim() : ReleasesPageUrl;
        var releaseNotes = GetOptionalString(root, "body")?.Trim() ?? string.Empty;

        AppReleaseAsset? installerAsset = null;
        AppReleaseAsset? portableAsset = null;
        AppReleaseAsset? portableStandaloneAsset = null;
        AppReleaseAsset? checksumsAsset = null;

        if (root.TryGetProperty("assets", out var assetsElement) && assetsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsElement.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var name = GetOptionalString(asset, "name")?.Trim();
                var downloadUrl = GetOptionalString(asset, "browser_download_url")?.Trim();
                var size = asset.TryGetProperty("size", out var sizeEl) && sizeEl.TryGetInt64(out var parsedSize)
                    ? parsedSize
                    : 0L;

                if (string.IsNullOrWhiteSpace(name) || !IsTrustedGitHubUrl(downloadUrl))
                {
                    continue;
                }

                var parsedAsset = new AppReleaseAsset(name, downloadUrl!, size);

                if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    checksumsAsset = parsedAsset;
                }
                else if (name.StartsWith("AppProof-Setup-", StringComparison.OrdinalIgnoreCase) &&
                         name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    installerAsset = parsedAsset;
                }
                else if (name.StartsWith("AppProof-Portable-Standalone-", StringComparison.OrdinalIgnoreCase) &&
                         name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    portableStandaloneAsset = parsedAsset;
                }
                else if (name.StartsWith("AppProof-Portable-", StringComparison.OrdinalIgnoreCase) &&
                         name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    portableAsset = parsedAsset;
                }
            }
        }

        var isUpdateAvailable = IsNewerVersion(normalizedCurrent, normalizedLatest);

        return new AppUpdateInfo(
            CurrentVersion: normalizedCurrent,
            LatestVersion: normalizedLatest,
            IsUpdateAvailable: isUpdateAvailable,
            ReleaseUrl: releaseUrl,
            ReleaseNotes: releaseNotes,
            InstallerAsset: installerAsset,
            PortableAsset: portableAsset,
            PortableStandaloneAsset: portableStandaloneAsset,
            ChecksumsAsset: checksumsAsset);
    }

    public static IReadOnlyDictionary<string, string> ParseSha256Sums(string content)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(content))
        {
            return result;
        }

        var lines = content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var match = Sha256LineRegex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            var hash = match.Groups["hash"].Value.ToLowerInvariant();
            var fileName = Path.GetFileName(match.Groups["file"].Value.Trim().TrimStart('*'));
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                result[fileName] = hash;
            }
        }

        return result;
    }

    public static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public async Task<AppUpdateCheckResult> CheckForUpdateAsync(CancellationToken cancellationToken = default)
    {
        var currentVersion = GetCurrentVersion();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(VersionCheckTimeout);

        try
        {
            using var request = CreateGitHubRequest(LatestReleaseApiUrl, currentVersion, acceptJson: true);
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new AppUpdateCheckResult(
                    Succeeded: false,
                    UpdateInfo: null,
                    Message: "Geen publieke release gevonden op GitHub (de repository is mogelijk privé of er is nog geen stabiele release).");
            }

            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                return new AppUpdateCheckResult(
                    Succeeded: false,
                    UpdateInfo: null,
                    Message: "GitHub-verzoeklimiet bereikt. Probeer het later opnieuw of open de releasepagina.",
                    WasRateLimitedOrOffline: true);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new AppUpdateCheckResult(
                    Succeeded: false,
                    UpdateInfo: null,
                    Message: $"Updatecontrole mislukt (HTTP {(int)response.StatusCode}).");
            }

            var json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            var updateInfo = ParseReleaseJson(json, currentVersion);
            if (updateInfo is null)
            {
                return new AppUpdateCheckResult(
                    Succeeded: false,
                    UpdateInfo: null,
                    Message: "Geen geldige stabiele release gevonden op GitHub.");
            }

            var message = updateInfo.IsUpdateAvailable
                ? $"AppProof v{updateInfo.LatestVersion} is beschikbaar (huidige versie: v{updateInfo.CurrentVersion})."
                : $"Je gebruikt al de nieuwste versie van AppProof (v{updateInfo.CurrentVersion}).";

            return new AppUpdateCheckResult(
                Succeeded: true,
                UpdateInfo: updateInfo,
                Message: message);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new AppUpdateCheckResult(
                Succeeded: false,
                UpdateInfo: null,
                Message: "Updatecontrole duurde te lang (time-out). Controleer je internetverbinding.",
                WasRateLimitedOrOffline: true);
        }
        catch (HttpRequestException)
        {
            return new AppUpdateCheckResult(
                Succeeded: false,
                UpdateInfo: null,
                Message: "Geen verbinding met GitHub mogelijk. Controleer je internetverbinding.",
                WasRateLimitedOrOffline: true);
        }
        catch (JsonException)
        {
            return new AppUpdateCheckResult(
                Succeeded: false,
                UpdateInfo: null,
                Message: "Onverwacht antwoord ontvangen van GitHub Releases.");
        }
    }

    public async Task<AppUpdateApplyResult> DownloadAndVerifyUpdateAsync(
        AppUpdateInfo updateInfo,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var installMode = DetectInstallMode();
        var preferStandalone = installMode == AppInstallMode.Portable && IsStandalonePortableProcess();
        var asset = updateInfo.SelectAssetFor(installMode, preferStandalone);

        if (asset is null)
        {
            var missingLabel = installMode == AppInstallMode.Installed ? "installer" : "portable versie";
            return new AppUpdateApplyResult(
                Succeeded: false,
                ShouldExitApp: false,
                Message: $"De release v{updateInfo.LatestVersion} bevat geen geschikte {missingLabel}. Open de releasepagina om handmatig te downloaden.");
        }

        if (updateInfo.ChecksumsAsset is null)
        {
            return new AppUpdateApplyResult(
                Succeeded: false,
                ShouldExitApp: false,
                Message: "SHA256SUMS.txt ontbreekt in deze release. Uit veiligheidsoverwegingen wordt de update niet automatisch gestart.");
        }

        if (!IsTrustedGitHubUrl(asset.DownloadUrl) || !IsTrustedGitHubUrl(updateInfo.ChecksumsAsset.DownloadUrl))
        {
            return new AppUpdateApplyResult(
                Succeeded: false,
                ShouldExitApp: false,
                Message: "Download geblokkeerd: ongeldige of niet-vertrouwde download-URL.");
        }

        var currentVersion = GetCurrentVersion();
        progress?.Report("SHA-256 controlebestand ophalen...");

        IReadOnlyDictionary<string, string> checksums;
        try
        {
            using var sumRequest = CreateGitHubRequest(updateInfo.ChecksumsAsset.DownloadUrl, currentVersion, acceptJson: false);
            using var sumResponse = await _httpClient.SendAsync(sumRequest, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
            if (!sumResponse.IsSuccessStatusCode)
            {
                return new AppUpdateApplyResult(
                    Succeeded: false,
                    ShouldExitApp: false,
                    Message: $"Kon SHA256SUMS.txt niet downloaden (HTTP {(int)sumResponse.StatusCode}).");
            }

            var sumText = await sumResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            checksums = ParseSha256Sums(sumText);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new AppUpdateApplyResult(
                Succeeded: false,
                ShouldExitApp: false,
                Message: $"Kon SHA256SUMS.txt niet ophalen: {ex.Message}");
        }

        if (!checksums.TryGetValue(asset.Name, out var expectedHash))
        {
            return new AppUpdateApplyResult(
                Succeeded: false,
                ShouldExitApp: false,
                Message: $"Geen SHA-256 hash gevonden voor {asset.Name} in SHA256SUMS.txt. Download afgebroken.");
        }

        var stagingDirectory = Path.Combine(Path.GetTempPath(), "AppProof-Updates");
        Directory.CreateDirectory(stagingDirectory);
        var tempFilePath = Path.Combine(stagingDirectory, $"{asset.Name}.{Guid.NewGuid():N}.download");

        try
        {
            progress?.Report($"AppProof v{updateInfo.LatestVersion} downloaden...");
            using var fileRequest = CreateGitHubRequest(asset.DownloadUrl, currentVersion, acceptJson: false);
            using var fileResponse = await _httpClient.SendAsync(fileRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!fileResponse.IsSuccessStatusCode)
            {
                return new AppUpdateApplyResult(
                    Succeeded: false,
                    ShouldExitApp: false,
                    Message: $"Download van {asset.Name} mislukt (HTTP {(int)fileResponse.StatusCode}).");
            }

            var totalBytes = fileResponse.Content.Headers.ContentLength ?? (asset.Size > 0 ? asset.Size : (long?)null);
            await using (var remoteStream = await fileResponse.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var localStream = new FileStream(tempFilePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long downloaded = 0;
                var lastReportedPercent = -1;

                while (true)
                {
                    var read = await remoteStream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    await localStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    downloaded += read;

                    if (totalBytes is > 0)
                    {
                        var percent = (int)Math.Clamp(downloaded * 100L / totalBytes.Value, 0, 100);
                        if (percent >= lastReportedPercent + 5 || percent == 100)
                        {
                            lastReportedPercent = percent;
                            progress?.Report($"AppProof v{updateInfo.LatestVersion} downloaden ({percent}%)...");
                        }
                    }
                }
            }

            progress?.Report("SHA-256 integriteit verifiëren...");
            var actualHash = await ComputeFileSha256Async(tempFilePath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteFile(tempFilePath);
                return new AppUpdateApplyResult(
                    Succeeded: false,
                    ShouldExitApp: false,
                    Message: "Beveiligingsfout: SHA-256 verificatie mislukt. Het gedownloade bestand is verwijderd en niet gestart.");
            }

            if (installMode == AppInstallMode.Installed)
            {
                var finalInstallerPath = Path.Combine(stagingDirectory, asset.Name);
                File.Move(tempFilePath, finalInstallerPath, overwrite: true);

                progress?.Report("SHA-256 geverifieerd. Installer starten...");
                _processStarter(new ProcessStartInfo(finalInstallerPath)
                {
                    UseShellExecute = true
                });

                return new AppUpdateApplyResult(
                    Succeeded: true,
                    ShouldExitApp: true,
                    Message: $"SHA-256 geverifieerd. Installer voor v{updateInfo.LatestVersion} gestart; AppProof wordt afgesloten.",
                    DownloadedFilePath: finalInstallerPath);
            }

            var portableDestination = ResolvePortableTargetPath(updateInfo.LatestVersion);
            File.Move(tempFilePath, portableDestination, overwrite: true);

            progress?.Report("SHA-256 geverifieerd. Map openen in Verkenner...");
            try
            {
                _processStarter(new ProcessStartInfo("explorer.exe", $"/select,\"{portableDestination}\"")
                {
                    UseShellExecute = true
                });
            }
            catch
            {
                // Opening Explorer is a convenience; the verified file is already saved.
            }

            return new AppUpdateApplyResult(
                Succeeded: true,
                ShouldExitApp: false,
                Message: $"Update v{updateInfo.LatestVersion} geverifieerd (SHA-256 OK) en opgeslagen als {Path.GetFileName(portableDestination)}. Sluit AppProof en start de nieuwe versie.",
                DownloadedFilePath: portableDestination);
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tempFilePath);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteFile(tempFilePath);
            return new AppUpdateApplyResult(
                Succeeded: false,
                ShouldExitApp: false,
                Message: $"Update downloaden of starten mislukt: {ex.Message}");
        }
    }

    public bool TryOpenReleasePage(string? releaseUrl, out string? errorMessage)
    {
        var targetUrl = IsTrustedGitHubUrl(releaseUrl) ? releaseUrl!.Trim() : ReleasesPageUrl;
        try
        {
            _processStarter(new ProcessStartInfo(targetUrl) { UseShellExecute = true });
            errorMessage = null;
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"Kon releasepagina niet openen: {ex.Message}";
            return false;
        }
    }

    private string ResolvePortableTargetPath(string latestVersion)
    {
        var currentProcessPath = _processPathProvider();
        string? targetDir = null;

        if (!string.IsNullOrWhiteSpace(currentProcessPath))
        {
            var currentDir = Path.GetDirectoryName(Path.GetFullPath(currentProcessPath));
            if (!string.IsNullOrWhiteSpace(currentDir) && IsDirectoryWritable(currentDir))
            {
                targetDir = currentDir;
            }
        }

        if (string.IsNullOrWhiteSpace(targetDir))
        {
            var downloads = _downloadsFolderProvider();
            if (!string.IsNullOrWhiteSpace(downloads))
            {
                Directory.CreateDirectory(downloads);
                targetDir = downloads;
            }
        }

        if (string.IsNullOrWhiteSpace(targetDir))
        {
            targetDir = Path.Combine(Path.GetTempPath(), "AppProof-Updates");
            Directory.CreateDirectory(targetDir);
        }

        var safeVersion = NormalizeVersionString(latestVersion) ?? "nieuw";
        var candidate = Path.Combine(targetDir, $"AppProof-v{safeVersion}.exe");
        if (!string.IsNullOrWhiteSpace(currentProcessPath) &&
            string.Equals(Path.GetFullPath(candidate), Path.GetFullPath(currentProcessPath), StringComparison.OrdinalIgnoreCase))
        {
            candidate = Path.Combine(targetDir, $"AppProof-v{safeVersion}-update.exe");
        }

        return candidate;
    }

    private static bool IsDirectoryWritable(string directory)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                return false;
            }

            var probePath = Path.Combine(directory, $".appproof-write-test-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probePath, string.Empty);
            File.Delete(probePath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        return new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(5)
        };
    }

    private static HttpRequestMessage CreateGitHubRequest(string url, string currentVersion, bool acceptJson)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", $"AppProof/{currentVersion}");
        if (acceptJson)
        {
            request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        }

        return request;
    }

    private static void StartProcess(ProcessStartInfo startInfo)
    {
        using var _ = Process.Start(startInfo);
    }

    private static string GetDefaultDownloadsFolder()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(profile)
            ? Path.Combine(Path.GetTempPath(), "AppProof-Updates")
            : Path.Combine(profile, "Downloads");
    }

    private static string GetAssemblyVersion()
    {
        var assembly = typeof(AppUpdateService).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            return informational;
        }

        var version = assembly.GetName().Version;
        return version is null
            ? "1.0.0"
            : $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
    }

    private static string? NormalizeVersionString(string? raw)
    {
        if (!TryParseVersion(raw, out var parsed))
        {
            return null;
        }

        return parsed.Revision > 0
            ? $"{parsed.Major}.{parsed.Minor}.{parsed.Build}.{parsed.Revision}"
            : $"{parsed.Major}.{parsed.Minor}.{parsed.Build}";
    }

    private static bool IsInsideDirectory(string filePath, string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
        {
            return false;
        }

        var normalizedRoot = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        return filePath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static string? GetOptionalString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static bool GetOptionalBool(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.True;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup of temp download.
        }
    }

    [GeneratedRegex(@"^(?<hash>[0-9a-fA-F]{64})\s+\*?(?<file>.+)$")]
    private static partial Regex Sha256LineRegex();
}
