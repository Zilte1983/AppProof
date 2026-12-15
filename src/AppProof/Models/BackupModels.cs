using System.ComponentModel;
using System.Runtime.CompilerServices;
using AppProof.Services;

namespace AppProof.Models;

public enum BackupRowVisualState
{
    Idle,
    Queued,
    Installing,
    Succeeded,
    AlreadyInstalled,
    RebootRequired,
    Failed
}

public sealed class BackupPackageItem : INotifyPropertyChanged
{
    private bool _isSelected = true;
    private string _status = Loc.Get("Backup_ItemReady");
    private string? _errorSummary;
    private BackupRowVisualState _rowVisualState = BackupRowVisualState.Idle;
    private string _installPhaseText = Loc.Get("Status_Installing");

    public string PackageIdentifier { get; set; } = string.Empty;
    public string Source { get; set; } = "winget";
    public string Version { get; set; } = string.Empty;
    public bool IsSystemComponent { get; set; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged();
            }
        }
    }

    public string Status
    {
        get => _status;
        set
        {
            if (_status != value)
            {
                _status = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsFailed));
                OnPropertyChanged(nameof(StatusTooltip));
            }
        }
    }

    public string? ErrorSummary
    {
        get => _errorSummary;
        set
        {
            if (_errorSummary != value)
            {
                _errorSummary = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusTooltip));
            }
        }
    }

    public BackupRowVisualState RowVisualState
    {
        get => _rowVisualState;
        set
        {
            if (_rowVisualState != value)
            {
                _rowVisualState = value;
                OnPropertyChanged();
            }
        }
    }

    public string InstallPhaseText
    {
        get => _installPhaseText;
        set
        {
            if (_installPhaseText != value)
            {
                _installPhaseText = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsFailed => RowVisualState == BackupRowVisualState.Failed
        || Status.StartsWith("Mislukt", StringComparison.OrdinalIgnoreCase)
        || Status.StartsWith("Failed", StringComparison.OrdinalIgnoreCase);

    public string VersionDisplay => string.IsNullOrWhiteSpace(Version) ? Loc.Get("Common_Latest") : Version;

    public string StatusTooltip => string.IsNullOrWhiteSpace(ErrorSummary)
        ? Status
        : $"{Status}: {ErrorSummary}";

    public void NotifyLanguageChanged()
    {
        if (RowVisualState == BackupRowVisualState.Idle)
        {
            if (string.Equals(Status, "Gereed", StringComparison.OrdinalIgnoreCase)
                || string.Equals(Status, "Ready", StringComparison.OrdinalIgnoreCase))
            {
                Status = Loc.Get("Backup_ItemReady");
            }
            else if (string.Equals(Status, "Geannuleerd", StringComparison.OrdinalIgnoreCase)
                || string.Equals(Status, "Canceled", StringComparison.OrdinalIgnoreCase))
            {
                Status = Loc.Get("Status_Canceled");
            }
        }
        else if (RowVisualState == BackupRowVisualState.Queued)
        {
            Status = Loc.Get("Status_Waiting");
        }
        else if (RowVisualState == BackupRowVisualState.Succeeded)
        {
            Status = Loc.Get("Backup_BadgeInstalled");
        }
        else if (RowVisualState == BackupRowVisualState.AlreadyInstalled)
        {
            Status = Loc.Get("Backup_BadgeAlreadyInstalled");
        }
        else if (RowVisualState == BackupRowVisualState.RebootRequired)
        {
            Status = Loc.Get("Status_RebootNeededBadge");
        }

        OnPropertyChanged(nameof(VersionDisplay));
        OnPropertyChanged(nameof(StatusTooltip));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class ManualAppEntry
{
    public string Name { get; set; } = string.Empty;
    public string Reason { get; set; } = Loc.Get("Backup_ReasonNotInWinGet");
    public bool IsSystemOrDriverNoise { get; set; }
}

public sealed record BackupScanResult(
    List<BackupPackageItem> WinGetPackages,
    List<ManualAppEntry> ManualApps,
    DateTimeOffset ScannedAt,
    string? SourceArgument = null,
    string? SourceIdentifier = null,
    string? SourceType = null);

public sealed record BackupInstallOutcome(
    int ExitCode,
    string StatusText,
    bool Succeeded,
    bool AlreadyInstalled,
    bool RequiresReboot,
    string? ErrorSummary = null);
