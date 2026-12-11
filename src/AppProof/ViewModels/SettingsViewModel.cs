using System.Windows;
using AppProof.Models;
using AppProof.Services;

namespace AppProof.ViewModels;

public sealed class SettingsViewModel : ViewModelBase
{
    private readonly SettingsService _settingsService;
    private readonly AppSettings _settings;
    private readonly AppUpdateService _appUpdateService;
    private readonly Action<AppUpdateInfo?>? _onAppUpdateFound;
    private readonly Action _requestAppShutdown;

    private bool _autoCheckAppUpdates;
    private bool _isCheckingAppUpdate;
    private bool _isDownloadingAppUpdate;
    private AppUpdateInfo? _detectedAppUpdate;
    private string _appUpdateStatusMessage;

    public SettingsViewModel(
        SettingsService settingsService,
        AppSettings settings,
        AppUpdateService? appUpdateService = null,
        AppUpdateInfo? initialAppUpdate = null,
        Action<AppUpdateInfo?>? onAppUpdateFound = null,
        Action? requestAppShutdown = null)
    {
        _settingsService = settingsService;
        _settings = settings;
        _appUpdateService = appUpdateService ?? new AppUpdateService();
        _onAppUpdateFound = onAppUpdateFound;
        _requestAppShutdown = requestAppShutdown ?? (() => Application.Current?.Shutdown());

        _autoCheckAppUpdates = settings.AutoCheckAppUpdates;
        _detectedAppUpdate = initialAppUpdate;
        _appUpdateStatusMessage = initialAppUpdate?.IsUpdateAvailable == true
            ? $"AppProof v{initialAppUpdate.LatestVersion} is beschikbaar (huidige versie: v{initialAppUpdate.CurrentVersion})."
            : "Klik op 'Controleer op updates' om direct te controleren via GitHub Releases.";

        CheckAppUpdateNowCommand = new AsyncRelayCommand(CheckAppUpdateNowAsync, () => !IsCheckingAppUpdate && !IsDownloadingAppUpdate);
        ApplyAppUpdateCommand = new AsyncRelayCommand(ApplyAppUpdateAsync, () => HasDetectedAppUpdate && !IsCheckingAppUpdate && !IsDownloadingAppUpdate);
        OpenAppReleasePageCommand = new RelayCommand(OpenAppReleasePage);
    }

    public bool AutoCheckAppUpdates
    {
        get => _autoCheckAppUpdates;
        set
        {
            if (SetProperty(ref _autoCheckAppUpdates, value))
            {
                _settings.AutoCheckAppUpdates = value;
                _settingsService.SaveSettings(_settings);
            }
        }
    }

    public string CurrentAppVersionDisplay => $"v{_appUpdateService.GetCurrentVersion()}";

    public AppInstallMode InstallMode => _appUpdateService.DetectInstallMode();

    public string InstallModeDisplay => InstallMode == AppInstallMode.Installed
        ? "Geïnstalleerde versie"
        : "Portable versie";

    public string AppVersionSummary => $"Versie {CurrentAppVersionDisplay}  ·  {InstallModeDisplay}";

    public string LastAppUpdateCheckDisplay => _settings.LastAppUpdateCheckUtc is DateTimeOffset lastCheck
        ? $"Laatst gecontroleerd: {lastCheck.ToLocalTime():dd-MM-yyyy HH:mm}"
        : "Laatst gecontroleerd: nog niet";

    public AppUpdateInfo? DetectedAppUpdate
    {
        get => _detectedAppUpdate;
        private set
        {
            if (SetProperty(ref _detectedAppUpdate, value))
            {
                OnPropertyChanged(nameof(HasDetectedAppUpdate));
                ApplyAppUpdateCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasDetectedAppUpdate => DetectedAppUpdate?.IsUpdateAvailable == true;

    public string ApplyAppUpdateButtonText => InstallMode == AppInstallMode.Installed
        ? "Nu bijwerken"
        : "Download update";

    public bool IsCheckingAppUpdate
    {
        get => _isCheckingAppUpdate;
        private set
        {
            if (SetProperty(ref _isCheckingAppUpdate, value))
            {
                CheckAppUpdateNowCommand.RaiseCanExecuteChanged();
                ApplyAppUpdateCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsDownloadingAppUpdate
    {
        get => _isDownloadingAppUpdate;
        private set
        {
            if (SetProperty(ref _isDownloadingAppUpdate, value))
            {
                CheckAppUpdateNowCommand.RaiseCanExecuteChanged();
                ApplyAppUpdateCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string AppUpdateStatusMessage
    {
        get => _appUpdateStatusMessage;
        private set => SetProperty(ref _appUpdateStatusMessage, value);
    }

    public AsyncRelayCommand CheckAppUpdateNowCommand { get; }
    public AsyncRelayCommand ApplyAppUpdateCommand { get; }
    public RelayCommand OpenAppReleasePageCommand { get; }

    public async Task CheckAppUpdateNowAsync()
    {
        if (IsCheckingAppUpdate || IsDownloadingAppUpdate)
        {
            return;
        }

        IsCheckingAppUpdate = true;
        AppUpdateStatusMessage = "Controleren op nieuwe AppProof-versie via GitHub Releases...";
        try
        {
            var result = await _appUpdateService.CheckForUpdateAsync();
            if (result.Succeeded)
            {
                _settings.LastAppUpdateCheckUtc = DateTimeOffset.UtcNow;
                _settingsService.SaveSettings(_settings);
                OnPropertyChanged(nameof(LastAppUpdateCheckDisplay));
                DetectedAppUpdate = result.UpdateInfo;
                _onAppUpdateFound?.Invoke(result.UpdateInfo);
            }

            AppUpdateStatusMessage = result.Message;
        }
        catch (Exception ex)
        {
            AppUpdateStatusMessage = $"Updatecontrole mislukt: {ex.Message}";
        }
        finally
        {
            IsCheckingAppUpdate = false;
        }
    }

    public async Task ApplyAppUpdateAsync()
    {
        if (DetectedAppUpdate is null || !DetectedAppUpdate.IsUpdateAvailable || IsDownloadingAppUpdate)
        {
            return;
        }

        IsDownloadingAppUpdate = true;
        AppUpdateStatusMessage = $"Update v{DetectedAppUpdate.LatestVersion} voorbereiden...";
        try
        {
            var progress = new Progress<string>(message => AppUpdateStatusMessage = message);
            var result = await _appUpdateService.DownloadAndVerifyUpdateAsync(DetectedAppUpdate, progress);
            AppUpdateStatusMessage = result.Message;

            if (result.Succeeded && result.ShouldExitApp)
            {
                _requestAppShutdown();
            }
        }
        catch (Exception ex)
        {
            AppUpdateStatusMessage = $"Update mislukt: {ex.Message}";
        }
        finally
        {
            IsDownloadingAppUpdate = false;
        }
    }

    private void OpenAppReleasePage()
    {
        if (!_appUpdateService.TryOpenReleasePage(DetectedAppUpdate?.ReleaseUrl, out var error) && !string.IsNullOrWhiteSpace(error))
        {
            AppUpdateStatusMessage = error;
        }
    }
}
