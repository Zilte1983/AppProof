namespace AppProof.Models;

public enum AppInstallMode
{
    Installed,
    Portable
}

public sealed record AppReleaseAsset(
    string Name,
    string DownloadUrl,
    long Size);

public sealed record AppUpdateInfo(
    string CurrentVersion,
    string LatestVersion,
    bool IsUpdateAvailable,
    string ReleaseUrl,
    string ReleaseNotes,
    AppReleaseAsset? InstallerAsset,
    AppReleaseAsset? PortableAsset,
    AppReleaseAsset? PortableStandaloneAsset,
    AppReleaseAsset? ChecksumsAsset)
{
    public AppReleaseAsset? SelectAssetFor(AppInstallMode installMode, bool preferStandalonePortable = false)
    {
        return installMode switch
        {
            AppInstallMode.Installed => InstallerAsset,
            AppInstallMode.Portable => preferStandalonePortable
                ? PortableStandaloneAsset ?? PortableAsset
                : PortableAsset ?? PortableStandaloneAsset,
            _ => null
        };
    }

    public bool HasVerifiedDownloadFor(AppInstallMode installMode, bool preferStandalonePortable = false)
    {
        return ChecksumsAsset is not null && SelectAssetFor(installMode, preferStandalonePortable) is not null;
    }
}

public sealed record AppUpdateCheckResult(
    bool Succeeded,
    AppUpdateInfo? UpdateInfo,
    string Message,
    bool WasRateLimitedOrOffline = false);

public sealed record AppUpdateApplyResult(
    bool Succeeded,
    bool ShouldExitApp,
    string Message,
    string? DownloadedFilePath = null);
