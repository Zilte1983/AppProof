using System.Windows;
using AppProof.Models;
using AppProof.Services;

namespace AppProof.ViewModels;

public sealed class LanguageOption : ViewModelBase
{
    private readonly string _resourceKey;

    public LanguageOption(AppLanguage language, string resourceKey)
    {
        Language = language;
        _resourceKey = resourceKey;
    }

    public AppLanguage Language { get; }
    public string Label => Loc.Get(_resourceKey);

    public void RefreshLabel() => OnPropertyChanged(nameof(Label));
}

public sealed class ThemeOption : ViewModelBase
{
    private readonly string _resourceKey;

    public ThemeOption(AppTheme theme, string resourceKey)
    {
        Theme = theme;
        _resourceKey = resourceKey;
    }

    public AppTheme Theme { get; }
    public string Label => Loc.Get(_resourceKey);

    public void RefreshLabel() => OnPropertyChanged(nameof(Label));
}

public sealed class SettingsViewModel : ViewModelBase
{
    private readonly SettingsService _settingsService;
    private readonly AppSettings _settings;
    private readonly AppUpdateService _appUpdateService;
    private readonly Action<AppUpdateInfo?>? _onAppUpdateFound;
    private readonly Action _requestAppShutdown;

    private AppLanguage _selectedLanguage;
    private AppTheme _selectedTheme;
    private bool _autoCheckAppUpdates;
    private bool _isCheckingAppUpdate;
    private bool _isDownloadingAppUpdate;
    private AppUpdateInfo? _detectedAppUpdate;
    private string _appUpdateStatusMessage;
    private bool _hasCustomStatusMessage;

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

        ThemeOptions =
        [
            new ThemeOption(AppTheme.OceanDark, "Settings_ThemeOceanDark"),
            new ThemeOption(AppTheme.OceanGlass, "Settings_ThemeOceanGlass"),
            new ThemeOption(AppTheme.MidnightObsidian, "Settings_ThemeMidnightObsidian"),
            new ThemeOption(AppTheme.CrystalLight, "Settings_ThemeCrystalLight")
        ];

        LanguageOptions =
        [
            new LanguageOption(AppLanguage.Auto, "Settings_LanguageAuto"),
            new LanguageOption(AppLanguage.Dutch, "Settings_LanguageDutch"),
            new LanguageOption(AppLanguage.English, "Settings_LanguageEnglish")
        ];

        _selectedTheme = Enum.IsDefined(settings.Theme) ? settings.Theme : AppTheme.OceanDark;
        _selectedLanguage = settings.Language;
        _autoCheckAppUpdates = settings.AutoCheckAppUpdates;
        _detectedAppUpdate = initialAppUpdate;
        _appUpdateStatusMessage = FormatInitialUpdateStatusMessage(initialAppUpdate);

        CheckAppUpdateNowCommand = new AsyncRelayCommand(CheckAppUpdateNowAsync, () => !IsCheckingAppUpdate && !IsDownloadingAppUpdate);
        ApplyAppUpdateCommand = new AsyncRelayCommand(ApplyAppUpdateAsync, () => HasDetectedAppUpdate && !IsCheckingAppUpdate && !IsDownloadingAppUpdate);
        OpenAppReleasePageCommand = new RelayCommand(OpenAppReleasePage);

        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
    }

    public IReadOnlyList<ThemeOption> ThemeOptions { get; }

    public AppTheme SelectedTheme
    {
        get => _selectedTheme;
        set
        {
            if (SetProperty(ref _selectedTheme, value))
            {
                _settings.Theme = value;
                _settingsService.SaveSettings(_settings);
                ThemeService.Instance.SetTheme(value);
            }
        }
    }

    public IReadOnlyList<LanguageOption> LanguageOptions { get; }

    public AppLanguage SelectedLanguage
    {
        get => _selectedLanguage;
        set
        {
            if (SetProperty(ref _selectedLanguage, value))
            {
                _settings.Language = value;
                _settingsService.SaveSettings(_settings);
                LocalizationService.Instance.SetLanguage(value);
            }
        }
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
        ? Loc.Get("Settings_InstallModeInstalled")
        : Loc.Get("Settings_InstallModePortable");

    public string AppVersionSummary => Loc.Format("Settings_VersionSummary", CurrentAppVersionDisplay, InstallModeDisplay);

    public string LastAppUpdateCheckDisplay => _settings.LastAppUpdateCheckUtc is DateTimeOffset lastCheck
        ? Loc.Format("Settings_LastCheckDisplay", lastCheck.ToLocalTime().ToString("dd-MM-yyyy HH:mm", Loc.CurrentCulture))
        : Loc.Format("Settings_LastCheckDisplay", Loc.Get("Settings_LastCheckNever"));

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
        ? Loc.Get("AppUpdate_PrimaryUpdateNow")
        : Loc.Get("AppUpdate_PrimaryDownload");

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

    public void Detach()
    {
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
    }

    public async Task CheckAppUpdateNowAsync()
    {
        if (IsCheckingAppUpdate || IsDownloadingAppUpdate)
        {
            return;
        }

        IsCheckingAppUpdate = true;
        _hasCustomStatusMessage = true;
        AppUpdateStatusMessage = Loc.Get("Settings_CheckingUpdates");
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
            AppUpdateStatusMessage = Loc.Format("Settings_CheckFailed", ex.Message);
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
        _hasCustomStatusMessage = true;
        AppUpdateStatusMessage = Loc.Format("Settings_UpdatePreparing", DetectedAppUpdate.LatestVersion);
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
            AppUpdateStatusMessage = Loc.Format("Settings_UpdateFailed", ex.Message);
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
            _hasCustomStatusMessage = true;
            AppUpdateStatusMessage = error;
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        foreach (var option in ThemeOptions)
        {
            option.RefreshLabel();
        }

        foreach (var option in LanguageOptions)
        {
            option.RefreshLabel();
        }

        OnPropertyChanged(nameof(InstallModeDisplay));
        OnPropertyChanged(nameof(AppVersionSummary));
        OnPropertyChanged(nameof(LastAppUpdateCheckDisplay));
        OnPropertyChanged(nameof(ApplyAppUpdateButtonText));

        if (!_hasCustomStatusMessage)
        {
            AppUpdateStatusMessage = FormatInitialUpdateStatusMessage(DetectedAppUpdate);
        }
    }

    private static string FormatInitialUpdateStatusMessage(AppUpdateInfo? initialAppUpdate)
    {
        return initialAppUpdate?.IsUpdateAvailable == true
            ? Loc.Format("AppUpdate_AvailableMessage", initialAppUpdate.LatestVersion, initialAppUpdate.CurrentVersion)
            : Loc.Get("Settings_UpdateStatusDefault");
    }
}
