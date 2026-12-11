using System.Text.Json.Serialization;

namespace AppProof.Models;

public sealed class HistoryEntry
{
    public const string ActionUpdate = "Update";
    public const string ActionRollback = "Rollback";
    public const string ActionRestore = "Herstel";

    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public string Action { get; set; } = ActionUpdate;
    public string AppName { get; set; } = string.Empty;
    public string PackageId { get; set; } = string.Empty;
    public string FromVersion { get; set; } = string.Empty;
    public string ToVersion { get; set; } = string.Empty;
    public bool Success { get; set; }
    public int ExitCode { get; set; }
    public bool RebootRequired { get; set; }
    public string? ErrorSummary { get; set; }

    [JsonIgnore]
    public string TimestampDisplay => Timestamp.ToLocalTime().ToString("dd-MM-yyyy HH:mm");

    [JsonIgnore]
    public string StatusDisplay => Success
        ? (RebootRequired ? "Herstart vereist" : "Geslaagd")
        : "Mislukt";

    [JsonIgnore]
    public string StatusTooltip
    {
        get
        {
            if (Success)
            {
                return RebootRequired
                    ? $"Voltooid met exitcode {ExitCode}. Herstart Windows later om de wijziging af te ronden."
                    : $"Succesvol voltooid (exitcode {ExitCode}).";
            }

            return string.IsNullOrWhiteSpace(ErrorSummary)
                ? $"Mislukt (exitcode {ExitCode})."
                : $"{ErrorSummary} (exitcode {ExitCode})";
        }
    }

    [JsonIgnore]
    public bool CanRollback =>
        string.Equals(Action, ActionUpdate, StringComparison.OrdinalIgnoreCase)
        && Success
        && IsKnownRollbackVersion(FromVersion);

    public static bool IsKnownRollbackVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return false;
        }

        var trimmed = version.Trim();
        if (trimmed.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Onbekend", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("N/A", StringComparison.OrdinalIgnoreCase)
            || trimmed == "-"
            || trimmed.StartsWith('<'))
        {
            return false;
        }

        return true;
    }
}
