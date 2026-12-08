using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace AppProof.Models;

public sealed partial class PackageUpdateItem : INotifyPropertyChanged
{
    private string _currentVersion = string.Empty;
    private bool _isSelected;
    private bool _isPinned;
    private bool _isUpdated;
    private PinType _pinType = PinType.None;
    private string _pinnedVersion = string.Empty;
    private string _status = "Beschikbaar";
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

    public string AvailableVersion { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            var effective = !IsPinned && !IsUpdated && value;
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
                if (_isPinned && _isSelected)
                {
                    _isSelected = false;
                    OnPropertyChanged(nameof(IsSelected));
                }

                OnPropertyChanged();
                OnPropertyChanged(nameof(CanSelectForUpdate));
                OnPropertyChanged(nameof(PinTooltip));
                OnPropertyChanged(nameof(PinSummary));
                OnPropertyChanged(nameof(PinChoiceLabel));
            }
        }
    }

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
            }
        }
    }

    public bool CanSelectForUpdate => !IsPinned && !IsBusy && !IsUpdated;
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

    public string PinChoiceLabel => PinType switch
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
            PinType.Gating when !string.IsNullOrWhiteSpace(PinnedVersion) => $"Vastgepind (Gating {PinnedVersion}): alleen updates binnen deze versie zijn toegestaan.",
            PinType.Gating => "Vastgepind (Gating): versie-pin actief.",
            PinType.Pinning => "Vastgepind (Pinning): wordt overgeslagen bij updates.",
            _ => "Niet vastgepind — klik om een pin-type te kiezen"
        };

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    [GeneratedRegex(@"^v?(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingMajorRegex();
}
