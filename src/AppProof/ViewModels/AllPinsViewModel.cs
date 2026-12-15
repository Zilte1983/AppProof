using System.Collections.ObjectModel;
using AppProof.Models;
using AppProof.Services;

namespace AppProof.ViewModels;

public sealed class AllPinsViewModel : ViewModelBase
{
    private readonly WinGetService _winGetService;
    private readonly Action<string> _onLog;
    private bool _isBusy;
    private string _statusText = string.Empty;

    public AllPinsViewModel(WinGetService winGetService, IEnumerable<PackagePinInfo> initialPins, Action<string> onLog)
    {
        _winGetService = winGetService;
        _onLog = onLog;
        Pins = new ObservableCollection<PackagePinInfo>(initialPins);

        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
        RemovePinCommand = new AsyncRelayCommand(p => RemovePinAsync(p as PackagePinInfo), p => !IsBusy && p is PackagePinInfo);

        UpdateStatusText();
    }

    public ObservableCollection<PackagePinInfo> Pins { get; }

    public bool PinsChanged { get; private set; }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RefreshCommand.RaiseCanExecuteChanged();
                RemovePinCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public bool HasNoPins => Pins.Count == 0;

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand RemovePinCommand { get; }

    public async Task RefreshAsync()
    {
        IsBusy = true;
        StatusText = Loc.Get("AllPins_Fetching");
        try
        {
            var fresh = await _winGetService.GetPinsAsync(_onLog);
            Pins.Clear();
            foreach (var pin in fresh)
            {
                Pins.Add(pin);
            }

            OnPropertyChanged(nameof(HasNoPins));
            UpdateStatusText();
        }
        catch (Exception ex)
        {
            StatusText = Loc.Format("AllPins_FetchFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RemovePinAsync(PackagePinInfo? pin)
    {
        if (pin is null)
        {
            return;
        }

        IsBusy = true;
        StatusText = Loc.Format("AllPins_Removing", pin.Name);
        try
        {
            var removed = await _winGetService.RemovePinAsync(pin.Id, _onLog);
            if (removed)
            {
                Pins.Remove(pin);
                PinsChanged = true;
                OnPropertyChanged(nameof(HasNoPins));
                StatusText = Loc.Format("AllPins_Removed", pin.Name);
            }
            else
            {
                StatusText = Loc.Format("AllPins_RemoveFailed", pin.Name);
            }
        }
        catch (Exception ex)
        {
            StatusText = Loc.Format("AllPins_RemoveError", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void UpdateStatusText()
    {
        StatusText = Pins.Count switch
        {
            0 => Loc.Get("AllPins_StatusNone"),
            1 => Loc.Get("AllPins_StatusOne"),
            _ => Loc.Format("AllPins_StatusMany", Pins.Count)
        };
    }
}
