using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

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
    private string _status = "Beschikbaar";
    private string _updatePhaseText = "Bijwerken...";
    private string? _errorSummary;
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
            }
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
        ? $"Hoofdversie ({MajorVersionMask})"
        : "Hoofdversie (niet beschikbaar)";

    public string PinSummary => PinType switch
    {
        PinType.Blocking => "Blocking",
        PinType.Gating when !string.IsNullOrWhiteSpace(PinnedVersion) => $"Gating ({PinnedVersion})",
        PinType.Gating => "Gating",
        PinType.Pinning => "Pinning",
        _ => string.Empty
    };

    public string PinChoiceLabel => IsBusy && RowVisualState != PackageRowVisualState.Updating
        ? "Bezig..."
        : PinType switch
        {
            PinType.Pinning => "Standaard",
            PinType.Blocking => "Blokkeren",
            PinType.Gating when !string.IsNullOrWhiteSpace(PinnedVersion) => PinnedVersion,
            PinType.Gating => "Versie-pin",
            _ => "Niet gepind"
        };

    public string PinTooltip => IsUpdated
        ? "Deze app is zojuist bijgewerkt. Klik op Scannen om de lijst te verversen."
        : PinType switch
        {
            PinType.Blocking => "Vastgepind (Blocking): alle updates zijn geblokkeerd.",
            PinType.Gating when !string.IsNullOrWhiteSpace(PinnedVersion) && !IsUpdateBlockedByPin =>
                $"Vastgepind (Gating {PinnedVersion}): versie {AvailableVersion} valt binnen deze hoofdversie en kan gewoon worden bijgewerkt.",
            PinType.Gating when !string.IsNullOrWhiteSpace(PinnedVersion) =>
                $"Vastgepind (Gating {PinnedVersion}): alleen updates binnen deze versie zijn toegestaan.",
            PinType.Gating => "Vastgepind (Gating): versie-pin actief.",
            PinType.Pinning => "Vastgepind (Pinning): wordt overgeslagen bij updates.",
            _ => "Niet vastgepind — klik om een pin-type te kiezen"
        };

    public string StatusCellTooltip => RowVisualState switch
    {
        PackageRowVisualState.Succeeded => "Succesvol bijgewerkt.",
        PackageRowVisualState.RebootRequired => "Bijgewerkt — herstart Windows later om de wijziging af te ronden.",
        PackageRowVisualState.Failed => !string.IsNullOrWhiteSpace(ErrorSummary) ? $"{Status}: {ErrorSummary}" : Status,
        PackageRowVisualState.Updating => $"{UpdatePhaseText} (zie Live WinGet-log voor details)",
        PackageRowVisualState.Queued => "Staat in de wachtrij om bijgewerkt te worden.",
        PackageRowVisualState.Pinned => PinTooltip,
        _ => PinType == PinType.Gating && !IsUpdateBlockedByPin ? PinTooltip : Status
    };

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
