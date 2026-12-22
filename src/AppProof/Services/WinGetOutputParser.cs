using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AppProof.Models;

namespace AppProof.Services;

public static partial class WinGetOutputParser
{
    private readonly record struct ColumnSpan(string Header, int StartIndex, int EndIndex);

    // Ordered longest-first so multi-word headers (e.g. "Pinned version") match before "Version".
    private static readonly string[] KnownColumnHeaders =
    [
        "Vastgepinde versie",
        "Pinned version",
        "Beschikbaar",
        "Available",
        "Pinversie",
        "Pin type",
        "Type pin",
        "Pin-type",
        "Pintype",
        "Version",
        "Versie",
        "Source",
        "Bron",
        "Name",
        "Naam",
        "Id"
    ];

    public static string CleanSingleLine(string rawLine)
    {
        if (string.IsNullOrEmpty(rawLine))
        {
            return string.Empty;
        }

        // Strip ANSI/VT terminal escape sequences before filtering progress fragments.
        var sanitized = rawLine.Contains('\x1B')
            ? AnsiEscapeRegex().Replace(rawLine, string.Empty)
            : rawLine;

        // Split on carriage return to strip WinGet progress bars and spinners.
        var segments = sanitized.Split('\r');
        for (var i = segments.Length - 1; i >= 0; i--)
        {
            var candidate = segments[i];
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            var trimmed = candidate.Trim();
            if (IsSpinnerOrProgressFragment(trimmed))
            {
                continue;
            }

            return candidate.TrimEnd();
        }

        return string.Empty;
    }

    public static List<string> CleanLines(string rawOutput)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(rawOutput))
        {
            return result;
        }

        var normalized = rawOutput.Replace("\r\n", "\n");
        foreach (var rawLine in normalized.Split('\n'))
        {
            var cleaned = CleanSingleLine(rawLine);
            result.Add(cleaned);
        }

        return result;
    }

    public static List<PackageUpdateItem> ParseUpgradeOutput(string rawOutput)
    {
        var lines = CleanLines(rawOutput);
        var items = new List<PackageUpdateItem>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 1; i < lines.Count; i++)
        {
            if (!IsSeparatorLine(lines[i]))
            {
                continue;
            }

            var headerLine = lines[i - 1];
            var columns = ParseHeaderColumns(headerLine);
            if (columns.Count < 4)
            {
                continue;
            }

            var nameCol = FindColumnIndex(columns, "name", "naam");
            var idCol = FindColumnIndex(columns, "id");
            var versionCol = FindColumnIndex(columns, "version", "versie");
            var availableCol = FindColumnIndex(columns, "available", "beschikbaar");
            var sourceCol = FindColumnIndex(columns, "source", "bron");

            if (nameCol < 0) nameCol = 0;
            if (idCol < 0) idCol = 1;
            if (versionCol < 0) versionCol = 2;
            if (availableCol < 0) availableCol = 3;
            if (sourceCol < 0 && columns.Count >= 5) sourceCol = 4;

            for (var row = i + 1; row < lines.Count; row++)
            {
                var line = lines[row];
                if (string.IsNullOrWhiteSpace(line) || IsFooterOrSummaryLine(line))
                {
                    break;
                }

                if (row + 1 < lines.Count && IsSeparatorLine(lines[row + 1]))
                {
                    break;
                }

                var values = SliceRow(line, columns);
                var name = GetColumnValue(values, nameCol);
                var id = GetColumnValue(values, idCol);
                var currentVersion = GetColumnValue(values, versionCol);
                var availableVersion = GetColumnValue(values, availableCol);
                var source = sourceCol >= 0 ? GetColumnValue(values, sourceCol) : string.Empty;

                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(availableVersion))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(currentVersion) && string.IsNullOrWhiteSpace(source))
                {
                    continue;
                }

                if (seenIds.Add(id))
                {
                    items.Add(new PackageUpdateItem
                    {
                        Name = string.IsNullOrWhiteSpace(name) ? id : name,
                        Id = id,
                        CurrentVersion = currentVersion,
                        AvailableVersion = availableVersion,
                        Source = source,
                        Status = Loc.Get("Status_Available")
                    });
                }
            }
        }

        return items;
    }

    public static List<PackagePinInfo> ParsePinListOutput(string rawOutput)
    {
        var lines = CleanLines(rawOutput);
        var pins = new List<PackagePinInfo>();

        for (var i = 1; i < lines.Count; i++)
        {
            if (!IsSeparatorLine(lines[i]))
            {
                continue;
            }

            var headerLine = lines[i - 1];
            var columns = ParseHeaderColumns(headerLine);
            if (columns.Count < 4)
            {
                continue;
            }

            var nameCol = FindColumnIndex(columns, "name", "naam");
            var idCol = FindColumnIndex(columns, "id");
            var versionCol = FindColumnIndex(columns, "version", "versie");
            var sourceCol = FindColumnIndex(columns, "source", "bron");
            var pinTypeCol = FindColumnIndex(columns, "pin type", "pintype", "type pin", "pin-type");
            var pinnedVersionCol = FindColumnIndex(columns, "pinned version", "vastgepinde versie", "pinversie");

            if (nameCol < 0) nameCol = 0;
            if (idCol < 0) idCol = 1;
            if (versionCol < 0) versionCol = 2;
            if (sourceCol < 0) sourceCol = 3;
            if (pinTypeCol < 0 && columns.Count >= 5) pinTypeCol = 4;
            if (pinnedVersionCol < 0 && columns.Count >= 6) pinnedVersionCol = 5;

            for (var row = i + 1; row < lines.Count; row++)
            {
                var line = lines[row];
                if (string.IsNullOrWhiteSpace(line) || IsFooterOrSummaryLine(line))
                {
                    break;
                }

                if (row + 1 < lines.Count && IsSeparatorLine(lines[row + 1]))
                {
                    break;
                }

                var values = SliceRow(line, columns);
                var name = GetColumnValue(values, nameCol);
                var id = GetColumnValue(values, idCol);
                var version = GetColumnValue(values, versionCol);
                var source = GetColumnValue(values, sourceCol);
                var rawPinType = pinTypeCol >= 0 ? GetColumnValue(values, pinTypeCol) : string.Empty;
                var pinnedVersion = pinnedVersionCol >= 0 ? GetColumnValue(values, pinnedVersionCol) : string.Empty;

                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                pins.Add(new PackagePinInfo
                {
                    Name = string.IsNullOrWhiteSpace(name) ? id : name,
                    Id = id,
                    Version = version,
                    Source = source,
                    PinType = ParsePinType(rawPinType, pinnedVersion),
                    PinnedVersion = pinnedVersion
                });
            }
        }

        return pins;
    }

    public static bool IsTruncatedId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        var trimmed = id.Trim();
        return trimmed.EndsWith('…') || trimmed.EndsWith("...", StringComparison.Ordinal);
    }

    public static List<string> ParseExportPackageIds(string jsonContent)
    {
        var ids = new List<string>();
        if (string.IsNullOrWhiteSpace(jsonContent))
        {
            return ids;
        }

        using var doc = JsonDocument.Parse(jsonContent);
        if (!doc.RootElement.TryGetProperty("Sources", out var sources) || sources.ValueKind != JsonValueKind.Array)
        {
            return ids;
        }

        foreach (var source in sources.EnumerateArray())
        {
            if (!source.TryGetProperty("Packages", out var packages) || packages.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var pkg in packages.EnumerateArray())
            {
                if (pkg.TryGetProperty("PackageIdentifier", out var idProp) && idProp.ValueKind == JsonValueKind.String)
                {
                    var id = idProp.GetString();
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        ids.Add(id);
                    }
                }
            }
        }

        return ids;
    }

    public static string ResolveTruncatedId(string truncatedId, IReadOnlyList<string> exportedIds)
    {
        if (!IsTruncatedId(truncatedId) || exportedIds.Count == 0)
        {
            return truncatedId;
        }

        var prefix = truncatedId.Trim();
        if (prefix.EndsWith("...", StringComparison.Ordinal))
        {
            prefix = prefix[..^3];
        }
        else if (prefix.EndsWith('…'))
        {
            prefix = prefix[..^1];
        }

        if (string.IsNullOrWhiteSpace(prefix))
        {
            return truncatedId;
        }

        var matches = exportedIds
            .Where(fullId => fullId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (matches.Count == 1)
        {
            return matches[0];
        }

        if (matches.Count > 1)
        {
            return matches.OrderBy(m => m.Length).First();
        }

        return truncatedId;
    }

    public static PackageDetails ParseShowOutput(string id, string version, string rawOutput)
    {
        var lines = CleanLines(rawOutput);
        string? releaseDate = null;
        string? releaseNotesUrl = null;
        string? homepage = null;
        string? publisherUrl = null;
        var releaseNotesBuilder = new StringBuilder();

        var inReleaseNotes = false;
        var releaseNotesIndent = 0;

        foreach (var rawLine in lines)
        {
            if (inReleaseNotes)
            {
                if (string.IsNullOrWhiteSpace(rawLine))
                {
                    if (releaseNotesBuilder.Length > 0)
                    {
                        releaseNotesBuilder.AppendLine();
                    }

                    continue;
                }

                var currentIndent = CountLeadingSpaces(rawLine);
                if (currentIndent > releaseNotesIndent)
                {
                    var stripCount = Math.Min(currentIndent, releaseNotesIndent + 2);
                    releaseNotesBuilder.AppendLine(rawLine[stripCount..]);
                    continue;
                }

                inReleaseNotes = false;
            }

            if (string.IsNullOrWhiteSpace(rawLine))
            {
                continue;
            }

            var lineIndent = CountLeadingSpaces(rawLine);
            var trimmed = rawLine.Trim();
            var colonIdx = trimmed.IndexOf(':');
            if (colonIdx <= 0)
            {
                continue;
            }

            var key = trimmed[..colonIdx].Trim();
            var value = trimmed[(colonIdx + 1)..].Trim();

            if (IsKey(key, "Release Notes", "Opmerkingen bij de release"))
            {
                inReleaseNotes = true;
                releaseNotesIndent = lineIndent;
                if (!string.IsNullOrWhiteSpace(value))
                {
                    releaseNotesBuilder.AppendLine(value);
                }
            }
            else if (IsKey(key, "Release Notes Url", "URL voor opmerkingen bij de release"))
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    releaseNotesUrl = value;
                }
            }
            else if (IsKey(key, "Release Date", "Releasedatum"))
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    releaseDate = value;
                }
            }
            else if (IsKey(key, "Homepage", "Startpagina"))
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    homepage = value;
                }
            }
            else if (IsKey(key, "Publisher Url", "URL van uitgever"))
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    publisherUrl = value;
                }
            }
        }

        var notes = releaseNotesBuilder.ToString().Trim();
        return new PackageDetails
        {
            Id = id,
            Version = version,
            ReleaseDate = releaseDate,
            ReleaseNotes = string.IsNullOrWhiteSpace(notes) ? null : notes,
            ReleaseNotesUrl = releaseNotesUrl,
            Homepage = homepage ?? publisherUrl
        };
    }

    public static List<string> ParseShowVersionsOutput(string rawOutput)
    {
        var lines = CleanLines(rawOutput);
        var versions = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 1; i < lines.Count; i++)
        {
            if (!IsVersionSeparatorLine(lines[i]))
            {
                continue;
            }

            var header = lines[i - 1].Trim();
            if (!IsKey(header, "Version", "Versie"))
            {
                continue;
            }

            for (var row = i + 1; row < lines.Count; row++)
            {
                var value = lines[row].Trim();
                if (string.IsNullOrWhiteSpace(value) || IsFooterOrSummaryLine(value))
                {
                    break;
                }

                // A single-column version value never contains interior spaces unless it's a footer note.
                if (value.Contains(' '))
                {
                    continue;
                }

                if (seen.Add(value))
                {
                    versions.Add(value);
                }
            }

            if (versions.Count > 0)
            {
                break;
            }
        }

        return versions;
    }

    public static string? MatchAvailableVersion(string? targetVersion, IReadOnlyList<string> availableVersions)
    {
        if (string.IsNullOrWhiteSpace(targetVersion) || availableVersions.Count == 0)
        {
            return null;
        }

        var target = targetVersion.Trim();

        // 1. Exact case-insensitive match takes precedence.
        foreach (var candidate in availableVersions)
        {
            if (string.Equals(candidate.Trim(), target, StringComparison.OrdinalIgnoreCase))
            {
                return candidate.Trim();
            }
        }

        // 2. Fallback: tolerate trailing .0 differences (e.g. "2.4.1.0" vs "2.4.1").
        var normalizedTarget = NormalizeVersionTrailingZeros(target);
        if (normalizedTarget is null)
        {
            return null;
        }

        foreach (var candidate in availableVersions)
        {
            var normalizedCandidate = NormalizeVersionTrailingZeros(candidate.Trim());
            if (normalizedCandidate is not null
                && string.Equals(normalizedCandidate, normalizedTarget, StringComparison.OrdinalIgnoreCase))
            {
                return candidate.Trim();
            }
        }

        return null;
    }

    public static string? ExtractErrorSummary(string stdout, string stderr, int exitCode)
    {
        // Windows ERROR_CANCELLED (1223), MSI ERROR_INSTALL_USEREXIT (1602), WinGet APPINSTALLER_CLI_ERROR_USER_CANCELLED (-1978335163 / 0x8A150045).
        if (exitCode is 1223 or 1602 or -1978335163)
        {
            return Loc.Get("WinGet_ErrorCanceled");
        }

        var candidate = FindLastMeaningfulLine(stderr) ?? FindLastMeaningfulLine(stdout);
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return GetKnownExitCodeDescription(exitCode) ?? Loc.Format("WinGet_ErrorExitCode", exitCode);
        }

        const int maxSummaryLength = 240;
        return candidate.Length <= maxSummaryLength
            ? candidate
            : candidate[..(maxSummaryLength - 3)].TrimEnd() + "...";
    }

    internal static string? GetKnownExitCodeDescription(int exitCode) => exitCode switch
    {
        5 or -2147024891 => Loc.Get("WinGet_ErrorAccessDenied"),
        1603 => Loc.Get("WinGet_ErrorInstallerFatal"),
        1618 => Loc.Get("WinGet_ErrorAnotherInstallRunning"),
        -1978335215 => Loc.Get("WinGet_ErrorHashMismatch"),
        -1978335226 => Loc.Get("WinGet_ErrorDownloadFailed"),
        -1978335212 => Loc.Get("WinGet_ErrorNoApplicableUpgrade"),
        -1978335189 => Loc.Get("WinGet_ErrorAlreadyInstalled"),
        _ => null
    };

    private static string? NormalizeVersionTrailingZeros(string version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        var trimmed = version.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        var parts = trimmed.Split('.');
        if (parts.Length < 2)
        {
            return null;
        }

        // Only normalize purely numeric dot-separated segments so pre-release suffixes aren't altered.
        foreach (var part in parts)
        {
            if (part.Length == 0 || !part.All(char.IsAsciiDigit))
            {
                return null;
            }
        }

        var end = parts.Length;
        while (end > 1 && IsAllZeros(parts[end - 1]))
        {
            end--;
        }

        return string.Join('.', parts.Take(end).Select(p => int.TryParse(p, out var n) ? n.ToString() : p));
    }

    private static bool IsAllZeros(string segment)
        => segment.Length > 0 && segment.All(c => c == '0');

    private static string? FindLastMeaningfulLine(string rawOutput)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
        {
            return null;
        }

        var lines = CleanLines(rawOutput);
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            var line = lines[i].Trim();
            if (string.IsNullOrWhiteSpace(line) || IsVersionSeparatorLine(line))
            {
                continue;
            }

            return line;
        }

        return null;
    }

    private static bool IsVersionSeparatorLine(string line)
    {
        var trimmed = line.Trim();
        return trimmed.Length >= 4 && trimmed.All(c => c == '-');
    }

    private static PinType ParsePinType(string rawPinType, string pinnedVersion)
    {
        var normalized = rawPinType.Trim().ToLowerInvariant();
        if (normalized.Contains("block") || normalized.Contains("blok"))
        {
            return PinType.Blocking;
        }

        if (normalized.Contains("gat") || normalized.Contains("versie") || !string.IsNullOrWhiteSpace(pinnedVersion))
        {
            return PinType.Gating;
        }

        return PinType.Pinning;
    }

    private static bool IsKey(string actual, params string[] expected)
    {
        foreach (var candidate in expected)
        {
            if (string.Equals(actual, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static int CountLeadingSpaces(string text)
    {
        var count = 0;
        while (count < text.Length && text[count] == ' ')
        {
            count++;
        }

        return count;
    }

    private static bool IsSpinnerOrProgressFragment(string trimmed)
    {
        if (trimmed is "-" or "\\" or "|" or "/")
        {
            return true;
        }

        if (trimmed.Contains('█')
            || trimmed.Contains('▒')
            || trimmed.Contains('▓')
            || trimmed.Contains('░')
            || trimmed.Contains('■')
            || trimmed.Contains('▀')
            || trimmed.Contains('▄')
            || trimmed.Contains('━'))
        {
            return true;
        }

        if (ProgressSizeRegex().IsMatch(trimmed) || ProgressPercentRegex().IsMatch(trimmed))
        {
            return true;
        }

        return false;
    }

    private static bool IsSeparatorLine(string line)
    {
        var trimmed = line.Trim();
        return trimmed.Length >= 20 && trimmed.All(c => c == '-');
    }

    private static bool IsFooterOrSummaryLine(string line)
    {
        var trimmed = line.Trim();
        if (FooterSummaryRegex().IsMatch(trimmed))
        {
            return true;
        }

        if (trimmed.StartsWith("The following packages", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("De volgende pakketten", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static List<ColumnSpan> ParseHeaderColumns(string headerLine)
    {
        if (string.IsNullOrWhiteSpace(headerLine))
        {
            return [];
        }

        // First try exact known NL/EN header matching so single-space separated columns
        // like "Version Source Pin type Pinned version" are never merged together.
        var occupied = new bool[headerLine.Length];
        var matched = new List<(string Header, int Start)>();

        foreach (var candidate in KnownColumnHeaders)
        {
            var searchStart = 0;
            while (searchStart <= headerLine.Length - candidate.Length)
            {
                var idx = headerLine.IndexOf(candidate, searchStart, StringComparison.OrdinalIgnoreCase);
                if (idx < 0)
                {
                    break;
                }

                var end = idx + candidate.Length;
                var leftBoundaryOk = idx == 0 || char.IsWhiteSpace(headerLine[idx - 1]);
                var rightBoundaryOk = end == headerLine.Length || char.IsWhiteSpace(headerLine[end]);

                if (leftBoundaryOk && rightBoundaryOk && !RangeOccupied(occupied, idx, end))
                {
                    MarkOccupied(occupied, idx, end);
                    matched.Add((headerLine[idx..end], idx));
                    break;
                }

                searchStart = idx + 1;
            }
        }

        if (matched.Count >= 4)
        {
            matched.Sort((a, b) => a.Start.CompareTo(b.Start));
            var knownColumns = new List<ColumnSpan>(matched.Count);
            for (var i = 0; i < matched.Count; i++)
            {
                var start = matched[i].Start;
                var end = i + 1 < matched.Count ? matched[i + 1].Start : int.MaxValue;
                knownColumns.Add(new ColumnSpan(matched[i].Header, start, end));
            }

            return knownColumns;
        }

        // Fallback for other Windows locales: split on 2+ spaces.
        var columns = new List<ColumnSpan>();
        var matches = HeaderColumnRegex().Matches(headerLine);
        for (var i = 0; i < matches.Count; i++)
        {
            var match = matches[i];
            var start = match.Index;
            var end = i + 1 < matches.Count ? matches[i + 1].Index : int.MaxValue;
            columns.Add(new ColumnSpan(match.Value.Trim(), start, end));
        }

        return columns;
    }

    private static bool RangeOccupied(bool[] occupied, int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            if (occupied[i])
            {
                return true;
            }
        }

        return false;
    }

    private static void MarkOccupied(bool[] occupied, int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            occupied[i] = true;
        }
    }

    private static int FindColumnIndex(IReadOnlyList<ColumnSpan> columns, params string[] names)
    {
        for (var i = 0; i < columns.Count; i++)
        {
            foreach (var name in names)
            {
                if (string.Equals(columns[i].Header, name, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static string[] SliceRow(string line, IReadOnlyList<ColumnSpan> columns)
    {
        var result = new string[columns.Count];
        var adjustedStarts = new int[columns.Count];

        for (var i = 0; i < columns.Count; i++)
        {
            if (i == 0)
            {
                adjustedStarts[i] = 0;
                continue;
            }

            var target = columns[i].StartIndex;
            if (target >= line.Length)
            {
                adjustedStarts[i] = line.Length;
                continue;
            }

            if (target > 0 && !char.IsWhiteSpace(line[target - 1]) && !char.IsWhiteSpace(line[target]))
            {
                var left = target;
                while (left > adjustedStarts[i - 1] && !char.IsWhiteSpace(line[left - 1]))
                {
                    left--;
                }

                var right = target;
                while (right < line.Length && !char.IsWhiteSpace(line[right]))
                {
                    right++;
                }

                while (right < line.Length && char.IsWhiteSpace(line[right]))
                {
                    right++;
                }

                var leftDist = target - left;
                var rightDist = right - target;
                adjustedStarts[i] = right < line.Length && rightDist <= leftDist ? right : left;
            }
            else
            {
                adjustedStarts[i] = target;
            }
        }

        for (var i = 0; i < columns.Count; i++)
        {
            var start = adjustedStarts[i];
            var end = i + 1 < columns.Count ? adjustedStarts[i + 1] : line.Length;
            if (start >= line.Length || end <= start)
            {
                result[i] = string.Empty;
                continue;
            }

            result[i] = line[start..Math.Min(end, line.Length)].Trim();
        }

        return result;
    }

    private static string GetColumnValue(string[] values, int index)
        => index >= 0 && index < values.Length ? values[index] : string.Empty;

    [GeneratedRegex(@"\S+(?: \S+)*")]
    private static partial Regex HeaderColumnRegex();

    [GeneratedRegex(@"^\d+\s+(upgrades?|updates?|pakketten|packages?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FooterSummaryRegex();

    [GeneratedRegex(@"\x1B(?:\[[0-9;?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\))")]
    private static partial Regex AnsiEscapeRegex();

    [GeneratedRegex(@"^\d+([.,]\d+)?\s*(KB|MB|GB|TB|KiB|MiB|GiB|B)\s*/\s*\d+([.,]\d+)?\s*(KB|MB|GB|TB|KiB|MiB|GiB|B)(\s*\(\d{1,3}([.,]\d+)?%\))?$", RegexOptions.IgnoreCase)]
    private static partial Regex ProgressSizeRegex();

    [GeneratedRegex(@"^\d{1,3}([.,]\d+)?\s*%$")]
    private static partial Regex ProgressPercentRegex();
}
