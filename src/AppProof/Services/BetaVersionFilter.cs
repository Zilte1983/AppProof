using System.Text.RegularExpressions;

namespace AppProof.Services;

public static partial class BetaVersionFilter
{
    public static bool IsPreRelease(string? packageId, string? availableVersion)
    {
        if (!string.IsNullOrWhiteSpace(availableVersion) && VersionPreReleaseRegex().IsMatch(availableVersion))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(packageId) && PackageIdPreReleaseRegex().IsMatch(packageId))
        {
            return true;
        }

        return false;
    }

    [GeneratedRegex(@"(alpha|beta|rc\d*|preview|prerelease|canary|nightly|dev|\d+b\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex VersionPreReleaseRegex();

    [GeneratedRegex(@"\.(alpha|beta|canary|nightly|preview|dev|insiders)(\.|$)", RegexOptions.IgnoreCase)]
    private static partial Regex PackageIdPreReleaseRegex();
}
