using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using AppProof.Services;

namespace AppProof.Models;

public enum PackageRowVisualState
{
    Idle,
    Pinned,
    Queued,
    Updating,
    Succeeded,
    RebootRequired,
    Failed
}

public sealed partial class PackageUpdateItem : INotifyPropertyChanged
{
    private string _currentVersion = string.Empty;
    private string _availableVersion = string.Empty;
    private bool _isSelected;
    private bool _isPinned;
    private bool _isUpdated;
    private PinType _pinType = PinType.None;
    private string _pinnedVersion = string.Empty;
    private string _status = Loc.Get("Status_Available");
    private string _updatePhaseText = Loc.Get("Status_Updating");
    private string? _errorSummary;
    private string? _lastLogFilePath;
    private int? _lastExitCode;
    private PackageRowVisualState _rowVisualState = PackageRowVisualState.Idle;
    private bool _isBusy;

    public string Name { get; set; } = string.Empty;
    public string Id { get; set; } = string.Empty;

    public string CurrentVersion
    {
        get => _currentVersion;
        set
        {
            if (_currentVersion != value)
            {
                _currentVersion = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(MajorVersionMask));
                OnPropertyChanged(nameof(CanPinMajorVersion));
                OnPropertyChanged(nameof(PinMajorMenuHeader));
            }
        }
    }

    public string AvailableVersion
    {
        get => _availableVersion;
        set
        {
            if (_availableVersion != value)
            {
                _availableVersion = value;
                OnPropertyChanged();
                SyncPinBlockingState();
            }
        }
    }

    public string Source { get; set; } = string.Empty;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            var effective = !IsUpdateBlockedByPin && !IsUpdated && value;
            if (_isSelected != effective)
            {
                _isSelected = effective;
                OnPropertyChanged();
            }
        }
    }

    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (_isPinned != value)
            {
                _isPinned = value;
                OnPropertyChanged();
                SyncPinBlockingState();
                OnPropertyChanged(nameof(PinTooltip));
                OnPropertyChanged(nameof(PinSummary));
                OnPropertyChanged(nameof(PinChoiceLabel));
            }
        }
    }

    /// <summary>
    /// True when the active pin actually prevents installing AvailableVersion.
    /// For Gating pins (e.g. "2.*"), updates that stay within the allowed mask (e.g. "2.106.1")
    /// are NOT blocked and remain selectable/updatable.
    /// </summary>
    public bool IsUpdateBlockedByPin => IsPinned && PinType switch
    {
        PinType.Gating => !IsVersionAllowedByGate(AvailableVersion, PinnedVersion),
        PinType.Pinning => true,
        PinType.Blocking => true,
        _ => true
    };

    public bool IsUpdated
    {
        get => _isUpdated;
        set
        {
            if (_isUpdated != value)
            {
                _isUpdated = value;
                if (_isUpdated && _isSelected)
                {
                    _isSelected = false;
                    OnPropertyChanged(nameof(IsSelected));
                }

                OnPropertyChanged();
                OnPropertyChanged(nameof(CanSelectForUpdate));
                OnPropertyChanged(nameof(CanModifyPin));
                OnPropertyChanged(nameof(PinChoiceLabel));
                OnPropertyChanged(nameof(PinTooltip));
            }
        }
    }

    public PinType PinType
    {
        get => _pinType;
        set
        {
            if (_pinType != value)
            {
                _pinType = value;
                OnPropertyChanged();
                SyncPinBlockingState();
                OnPropertyChanged(nameof(PinTooltip));
                OnPropertyChanged(nameof(PinSummary));
                OnPropertyChanged(nameof(PinChoiceLabel));
            }
        }
    }

    public string PinnedVersion
    {
        get => _pinnedVersion;
        set
        {
            if (_pinnedVersion != value)
            {
                _pinnedVersion = value;
                OnPropertyChanged();
                SyncPinBlockingState();
                OnPropertyChanged(nameof(PinTooltip));
                OnPropertyChanged(nameof(PinSummary));
                OnPropertyChanged(nameof(PinChoiceLabel));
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
                OnPropertyChanged(nameof(StatusCellTooltip));
            }
        }
    }

    public string UpdatePhaseText
    {
        get => _updatePhaseText;
        set
        {
            if (_updatePhaseText != value)
            {
                _updatePhaseText = value;
                OnPropertyChanged();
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
                OnPropertyChanged(nameof(StatusCellTooltip));
                OnPropertyChanged(nameof(FailureDetailText));
            }
        }
    }

    public string? LastLogFilePath
    {
        get => _lastLogFilePath;
        set
        {
            if (_lastLogFilePath != value)
            {
                _lastLogFilePath = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasLogFile));
            }
        }
    }

    public int? LastExitCode
    {
        get => _lastExitCode;
        set
        {
            if (_lastExitCode != value)
            {
                _lastExitCode = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FailureDetailText));
            }
        }
    }

    public bool HasFailureDetails => RowVisualState == PackageRowVisualState.Failed;

    public bool HasLogFile => !string.IsNullOrWhiteSpace(LastLogFilePath) && File.Exists(LastLogFilePath);

    public string FailureDetailText
    {
        get
        {
            if (RowVisualState != PackageRowVisualState.Failed)
            {
                return string.Empty;
            }

            if (!string.IsNullOrWhiteSpace(ErrorSummary))
            {
                return LastExitCode.HasValue
                    ? Loc.Format("Main_FailureDetailWithCode", ErrorSummary, LastExitCode.Value)
                    : ErrorSummary;
            }

            return LastExitCode.HasValue
                ? Loc.Format("WinGet_ErrorExitCode", LastExitCode.Value)
                : Status;
        }
    }

    public PackageRowVisualState RowVisualState
    {
        get => _rowVisualState;
        set
        {
            if (_rowVisualState != value)
            {
                _rowVisualState = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusCellTooltip));
                OnPropertyChanged(nameof(HasFailureDetails));
                OnPropertyChanged(nameof(FailureDetailText));
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (_isBusy != value)
            {
                _isBusy = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanSelectForUpdate));
                OnPropertyChanged(nameof(CanModifyPin));
                OnPropertyChanged(nameof(PinChoiceLabel));
            }
        }
    }

    public bool CanSelectForUpdate => !IsUpdateBlockedByPin && !IsBusy && !IsUpdated;
    public bool CanModifyPin => !IsBusy && !IsUpdated;

    public string? MajorVersionMask
    {
        get
        {
            var match = LeadingMajorRegex().Match(CurrentVersion.Trim());
            return match.Success ? $"{match.Groups[1].Value}.*" : null;
        }
    }

    public bool CanPinMajorVersion => MajorVersionMask is not null;

    public string PinMajorMenuHeader => MajorVersionMask is not null
        ? Loc.Format("Pin_MajorHeaderAvailable", MajorVersionMask)
        : Loc.Get("Pin_MajorHeaderUnavailable");

    public string PinSummary => PinType switch
    {
        PinType.Blocking => "Blocking",
        PinType.Gating when !string.IsNullOrWhiteSpace(PinnedVersion) => $"Gating ({PinnedVersion})",
        PinType.Gating => "Gating",
        PinType.Pinning => "Pinning",
        _ => string.Empty
    };

    public string PinChoiceLabel => IsBusy && RowVisualState != PackageRowVisualState.Updating
        ? Loc.Get("Pin_ChoiceBusy")
        : PinType switch
        {
            PinType.Pinning => Loc.Get("Pin_ChoiceStandard"),
            PinType.Blocking => Loc.Get("Pin_ChoiceBlocking"),
            PinType.Gating when !string.IsNullOrWhiteSpace(PinnedVersion) => PinnedVersion,
            PinType.Gating => Loc.Get("Pin_ChoiceVersionPin"),
            _ => Loc.Get("Pin_ChoiceNone")
        };

    public string PinTooltip => IsUpdated
        ? Loc.Get("Pin_TooltipUpdated")
        : PinType switch
        {
            PinType.Blocking => Loc.Get("Pin_TooltipBlocking"),
            PinType.Gating when !string.IsNullOrWhiteSpace(PinnedVersion) && !IsUpdateBlockedByPin =>
                Loc.Format("Pin_TooltipGatingAllowed", PinnedVersion, AvailableVersion),
            PinType.Gating when !string.IsNullOrWhiteSpace(PinnedVersion) =>
                Loc.Format("Pin_TooltipGatingBlocked", PinnedVersion),
            PinType.Gating => Loc.Get("Pin_TooltipGatingGeneric"),
            PinType.Pinning => Loc.Get("Pin_TooltipPinning"),
            _ => Loc.Get("Pin_TooltipNone")
        };

    public string StatusCellTooltip => RowVisualState switch
    {
        PackageRowVisualState.Succeeded => Loc.Get("Status_CellTooltipSucceeded"),
        PackageRowVisualState.RebootRequired => Loc.Get("Status_CellTooltipReboot"),
        PackageRowVisualState.Failed => !string.IsNullOrWhiteSpace(ErrorSummary)
            ? Loc.Format("Status_CellTooltipFailedWithError", Status, ErrorSummary)
            : Loc.Format("Status_CellTooltipFailed", Status),
        PackageRowVisualState.Updating => Loc.Format("Status_CellTooltipUpdating", UpdatePhaseText),
        PackageRowVisualState.Queued => Loc.Get("Status_CellTooltipQueued"),
        PackageRowVisualState.Pinned => PinTooltip,
        _ => PinType == PinType.Gating && !IsUpdateBlockedByPin ? PinTooltip : Status
    };

    public void NotifyLanguageChanged()
    {
        if (RowVisualState == PackageRowVisualState.Idle)
        {
            if (string.Equals(Status, "Beschikbaar", StringComparison.OrdinalIgnoreCase)
                || string.Equals(Status, "Available", StringComparison.OrdinalIgnoreCase))
            {
                Status = Loc.Get("Status_Available");
            }
            else if (string.Equals(Status, "Geannuleerd", StringComparison.OrdinalIgnoreCase)
                || string.Equals(Status, "Canceled", StringComparison.OrdinalIgnoreCase))
            {
                Status = Loc.Get("Status_Canceled");
            }
        }
        else if (RowVisualState == PackageRowVisualState.Pinned)
        {
            Status = Loc.Format("Status_PinnedFormat", PinSummary);
        }
        else if (RowVisualState == PackageRowVisualState.Queued)
        {
            Status = Loc.Get("Status_Waiting");
        }
        else if (RowVisualState == PackageRowVisualState.Succeeded)
        {
            Status = Loc.Get("Status_Updated");
        }
        else if (RowVisualState == PackageRowVisualState.RebootRequired)
        {
            Status = Loc.Get("Status_UpdatedRebootNeeded");
        }

        OnPropertyChanged(nameof(PinMajorMenuHeader));
        OnPropertyChanged(nameof(PinChoiceLabel));
        OnPropertyChanged(nameof(PinTooltip));
        OnPropertyChanged(nameof(StatusCellTooltip));
        OnPropertyChanged(nameof(FailureDetailText));
    }

    /// <summary>
    /// Evaluates whether an available version falls within a WinGet gating mask such as "2.*" or "1.4.*".
    /// </summary>
    public static bool IsVersionAllowedByGate(string? availableVersion, string? pinnedVersionMask)
    {
        if (string.IsNullOrWhiteSpace(availableVersion) || string.IsNullOrWhiteSpace(pinnedVersionMask))
        {
            return false;
        }

        var avail = NormalizeVersionPrefix(availableVersion);
        var mask = NormalizeVersionPrefix(pinnedVersionMask);
        if (string.IsNullOrEmpty(avail) || string.IsNullOrEmpty(mask))
        {
            return false;
        }

        if (mask.EndsWith(".*", StringComparison.Ordinal))
        {
            var basePrefix = mask[..^2];
            if (string.IsNullOrEmpty(basePrefix))
            {
                return false;
            }

            return string.Equals(avail, basePrefix, StringComparison.OrdinalIgnoreCase)
                || avail.StartsWith(basePrefix + ".", StringComparison.OrdinalIgnoreCase);
        }

        if (mask.EndsWith('*'))
        {
            var rawPrefix = mask[..^1];
            return !string.IsNullOrEmpty(rawPrefix)
                && avail.StartsWith(rawPrefix, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(avail, mask, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeVersionPrefix(string version)
    {
        var trimmed = version.Trim();
        if (trimmed.Length > 1 && (trimmed[0] == 'v' || trimmed[0] == 'V') && char.IsDigit(trimmed[1]))
        {
            return trimmed[1..];
        }

        return trimmed;
    }

    private void SyncPinBlockingState()
    {
        var blocked = IsUpdateBlockedByPin;
        if (blocked && _isSelected)
        {
            _isSelected = false;
            OnPropertyChanged(nameof(IsSelected));
        }

        if (blocked && !_isUpdated && _rowVisualState != PackageRowVisualState.Updating)
        {
            RowVisualState = PackageRowVisualState.Pinned;
        }
        else if (!blocked && _rowVisualState == PackageRowVisualState.Pinned)
        {
            RowVisualState = PackageRowVisualState.Idle;
        }

        OnPropertyChanged(nameof(IsUpdateBlockedByPin));
        OnPropertyChanged(nameof(CanSelectForUpdate));
        OnPropertyChanged(nameof(PinTooltip));
        OnPropertyChanged(nameof(StatusCellTooltip));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    [GeneratedRegex(@"^v?(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingMajorRegex();
}
