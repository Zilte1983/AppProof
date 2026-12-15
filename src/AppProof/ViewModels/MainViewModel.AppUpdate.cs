using System.Windows;
using AppProof.Models;
using AppProof.Services;

namespace AppProof.ViewModels;

public sealed partial class MainViewModel
{
    private readonly CancellationTokenSource _backgroundTasksCts = new();
    private Action _requestAppShutdown = () => Application.Current?.Shutdown();
    private AppUpdateInfo? _availableAppUpdate;
    private bool _isAppUpdateDismissed;
    private bool _isDownloadingAppUpdate;
    private string _appUpdateBannerDetail = string.Empty;
    private int _appUpdateCheckStarted;

    public AppUpdateService AppUpdateService => _appUpdateService;

    public AppUpdateInfo? AvailableAppUpdate
    {
        get => _availableAppUpdate;
        private set
        {
            if (SetProperty(ref _availableAppUpdate, value))
            {
                OnPropertyChanged(nameof(HasAvailableAppUpdate));
                OnPropertyChanged(nameof(IsAppUpdateBannerVisible));
                OnPropertyChanged(nameof(AppUpdateBannerTitle));
                OnPropertyChanged(nameof(AppUpdateBannerDetail));
                OnPropertyChanged(nameof(AppUpdatePrimaryButtonText));
                RaiseAppUpdateCommandStates();
            }
        }
    }

    public bool HasAvailableAppUpdate => AvailableAppUpdate?.IsUpdateAvailable == true;

    public bool IsAppUpdateBannerVisible => HasAvailableAppUpdate && !_isAppUpdateDismissed;

    public bool IsDownloadingAppUpdate
    {
        get => _isDownloadingAppUpdate;
        private set
        {
            if (SetProperty(ref _isDownloadingAppUpdate, value))
            {
                OnPropertyChanged(nameof(AppUpdateBannerDetail));
                RaiseAppUpdateCommandStates();
            }
        }
    }

    public string AppUpdateBannerTitle => AvailableAppUpdate is null
        ? string.Empty
        : Loc.Format("AppUpdate_BannerTitle", AvailableAppUpdate.LatestVersion, AvailableAppUpdate.CurrentVersion);

    public string AppUpdateBannerDetail
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_appUpdateBannerDetail))
            {
                return _appUpdateBannerDetail;
            }

            return _appUpdateService.DetectInstallMode() == AppInstallMode.Installed
                ? Loc.Get("AppUpdate_BannerDetailInstalled")
                : Loc.Get("AppUpdate_BannerDetailPortable");
        }
    }

    public string AppUpdatePrimaryButtonText => _appUpdateService.DetectInstallMode() == AppInstallMode.Installed
        ? Loc.Get("AppUpdate_PrimaryUpdateNow")
        : Loc.Get("AppUpdate_PrimaryDownload");

    public AsyncRelayCommand ApplyAppUpdateCommand { get; private set; } = null!;
    public RelayCommand OpenAppReleaseCommand { get; private set; } = null!;
    public RelayCommand DismissAppUpdateBannerCommand { get; private set; } = null!;

    private void InitializeAppUpdateCommands()
    {
        ApplyAppUpdateCommand = new AsyncRelayCommand(
            ApplyAppUpdateAsync,
            () => AvailableAppUpdate?.IsUpdateAvailable == true && !IsDownloadingAppUpdate && !IsUpdating);
        OpenAppReleaseCommand = new RelayCommand(
            OpenAppReleasePage,
            () => AvailableAppUpdate is not null);
        DismissAppUpdateBannerCommand = new RelayCommand(
            DismissAppUpdateBanner,
            () => IsAppUpdateBannerVisible && !IsDownloadingAppUpdate);
    }

    private void RaiseAppUpdateCommandStates()
    {
        ApplyAppUpdateCommand?.RaiseCanExecuteChanged();
        OpenAppReleaseCommand?.RaiseCanExecuteChanged();
        DismissAppUpdateBannerCommand?.RaiseCanExecuteChanged();
    }

    internal void SetAppShutdownHandler(Action handler)
    {
        _requestAppShutdown = handler;
    }

    public void CancelBackgroundTasks()
    {
        LocalizationService.Instance.LanguageChanged -= OnLocalizationLanguageChanged;

        try
        {
            if (!_backgroundTasksCts.IsCancellationRequested)
            {
                _backgroundTasksCts.Cancel();
            }
        }
        catch (ObjectDisposedException)
        {
            // Already disposed.
        }
    }

    public void ApplyDetectedAppUpdate(AppUpdateInfo? updateInfo)
    {
        _isAppUpdateDismissed = false;
        _appUpdateBannerDetail = string.Empty;
        AvailableAppUpdate = updateInfo?.IsUpdateAvailable == true ? updateInfo : null;
        OnPropertyChanged(nameof(IsAppUpdateBannerVisible));
        OnPropertyChanged(nameof(AppUpdateBannerDetail));
        RaiseAppUpdateCommandStates();
    }

    public async Task CheckForAppUpdatesSilentlyAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _appUpdateCheckStarted, 1) != 0)
        {
            return;
        }

        if (!AppUpdateService.ShouldRunAutomaticCheck(_settings, DateTimeOffset.UtcNow))
        {
            return;
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _backgroundTasksCts.Token);
        try
        {
            var result = await _appUpdateService.CheckForUpdateAsync(linkedCts.Token).ConfigureAwait(false);
            if (linkedCts.IsCancellationRequested)
            {
                return;
            }

            if (result.Succeeded)
            {
                _settings.LastAppUpdateCheckUtc = DateTimeOffset.UtcNow;
                try
                {
                    _settingsService.SaveSettings(_settings);
                }
                catch
                {
                    // Silent background check must never disturb the user if settings cannot be written.
                }

                if (result.UpdateInfo?.IsUpdateAvailable == true)
                {
                    var update = result.UpdateInfo;
                    await DispatchToUiAsync(() => ApplyDetectedAppUpdate(update)).ConfigureAwait(false);
                    AppendLog(Loc.Format("AppUpdate_LogAvailable", update.LatestVersion, update.CurrentVersion));
                }
            }
        }
        catch
        {
            // Background update checks fail silently when offline or rate-limited.
        }
    }

    public async Task ApplyAppUpdateAsync()
    {
        if (AvailableAppUpdate is null || !AvailableAppUpdate.IsUpdateAvailable || IsDownloadingAppUpdate || IsUpdating)
        {
            return;
        }

        IsDownloadingAppUpdate = true;
        SetBannerDetail(Loc.Format("Settings_UpdatePreparing", AvailableAppUpdate.LatestVersion));
        StatusMessage = AppUpdateBannerDetail;
        AppendLog(Loc.Format("AppUpdate_LogStarted", AvailableAppUpdate.LatestVersion));

        try
        {
            var progress = new Progress<string>(message =>
            {
                SetBannerDetail(message);
                StatusMessage = message;
            });

            var result = await _appUpdateService.DownloadAndVerifyUpdateAsync(AvailableAppUpdate, progress);
            SetBannerDetail(result.Message);
            StatusMessage = result.Message;
            AppendLog($"[AppProof] {result.Message}");
            TriggerStatusHighlight();

            if (result.Succeeded && result.ShouldExitApp)
            {
                _requestAppShutdown();
            }
        }
        catch (Exception ex)
        {
            var error = Loc.Format("AppUpdate_SelfUpdateFailed", ex.Message);
            SetBannerDetail(error);
            StatusMessage = error;
            AppendLog($"[AppProof] {error}");
        }
        finally
        {
            IsDownloadingAppUpdate = false;
        }
    }

    private void OpenAppReleasePage()
    {
        if (!_appUpdateService.TryOpenReleasePage(AvailableAppUpdate?.ReleaseUrl, out var error) && !string.IsNullOrWhiteSpace(error))
        {
            StatusMessage = error;
        }
    }

    private void DismissAppUpdateBanner()
    {
        _isAppUpdateDismissed = true;
        OnPropertyChanged(nameof(IsAppUpdateBannerVisible));
        RaiseAppUpdateCommandStates();
    }

    private void SetBannerDetail(string message)
    {
        _appUpdateBannerDetail = message;
        OnPropertyChanged(nameof(AppUpdateBannerDetail));
    }

    private static async Task DispatchToUiAsync(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        await dispatcher.InvokeAsync(action);
    }
}
