using System.IO;
using System.Text.Json.Serialization;
using AppProof.Services;

namespace AppProof.Models;

public enum HistoryStatusKind
{
    Succeeded,
    RebootRequired,
    Failed
}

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
    public string? LogFilePath { get; set; }

    [JsonIgnore]
    public string TimestampDisplay => Timestamp.ToLocalTime().ToString("dd-MM-yyyy HH:mm");

    [JsonIgnore]
    public HistoryStatusKind StatusKind => Success
        ? (RebootRequired ? HistoryStatusKind.RebootRequired : HistoryStatusKind.Succeeded)
        : HistoryStatusKind.Failed;

    [JsonIgnore]
    public string ActionDisplay => Action switch
    {
        ActionUpdate => Loc.Get("History_ActionUpdate"),
        ActionRollback => Loc.Get("History_ActionRollback"),
        ActionRestore or "Restore" => Loc.Get("History_ActionRestore"),
        _ => Action
    };

    [JsonIgnore]
    public string StatusDisplay => StatusKind switch
    {
        HistoryStatusKind.Succeeded => Loc.Get("History_StatusSucceeded"),
        HistoryStatusKind.RebootRequired => Loc.Get("History_StatusRebootRequired"),
        _ => Loc.Get("History_StatusFailed")
    };

    [JsonIgnore]
    public string StatusTooltip
    {
        get
        {
            if (Success)
            {
                return RebootRequired
                    ? Loc.Format("History_TooltipReboot", ExitCode)
                    : Loc.Format("History_TooltipSucceeded", ExitCode);
            }

            return string.IsNullOrWhiteSpace(ErrorSummary)
                ? Loc.Format("History_TooltipFailedNoError", ExitCode)
                : Loc.Format("History_TooltipFailedWithError", ErrorSummary, ExitCode);
        }
    }

    [JsonIgnore]
    public bool HasFailureDetails => !Success;

    [JsonIgnore]
    public bool HasLogFile => !string.IsNullOrWhiteSpace(LogFilePath) && File.Exists(LogFilePath);

    [JsonIgnore]
    public string FailureDetailText => Success
        ? string.Empty
        : string.IsNullOrWhiteSpace(ErrorSummary)
            ? Loc.Format("History_TooltipFailedNoError", ExitCode)
            : Loc.Format("History_TooltipFailedWithError", ErrorSummary, ExitCode);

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
