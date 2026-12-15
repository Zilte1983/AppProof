using System.Windows;
using AppProof.Models;
using AppProof.Services;
using AppProof.ViewModels;
using AppProof.Views;
using Microsoft.Toolkit.Uwp.Notifications;

namespace AppProof;

public partial class App : Application
{
    public const string CleanupArgument = "--cleanup";
    public const string CleanupKeepDataArgument = "--cleanup-keep-data";
    public const string AutoBackupArgument = TaskSchedulerService.AutoBackupArgument;

    private MainWindow? _mainWindow;
    private MainViewModel? _mainViewModel;

    internal static bool SuppressStartupForTests { get; set; }

    internal static bool TryGetCleanupMode(IReadOnlyList<string> args, out bool deleteSettings)
    {
        if (args.Any(a => string.Equals(a, CleanupKeepDataArgument, StringComparison.OrdinalIgnoreCase)))
        {
            deleteSettings = false;
            return true;
        }

        if (args.Any(a => string.Equals(a, CleanupArgument, StringComparison.OrdinalIgnoreCase)))
        {
            deleteSettings = true;
            return true;
        }

        deleteSettings = false;
        return false;
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (SuppressStartupForTests)
        {
            return;
        }

        var args = e.Args ?? [];
        var isCheckOnly = args.Any(a => string.Equals(a, TaskSchedulerService.CheckOnlyArgument, StringComparison.OrdinalIgnoreCase));
        var isAutoBackup = args.Any(a => string.Equals(a, AutoBackupArgument, StringComparison.OrdinalIgnoreCase));
        var isCleanup = TryGetCleanupMode(args, out var deleteSettingsOnCleanup);
        var openHistoryOnStartup = args.Any(a => string.Equals(a, ElevationService.OpenHistoryArgument, StringComparison.OrdinalIgnoreCase));
        var openBackupOnStartup = args.Any(a => string.Equals(a, ElevationService.OpenBackupArgument, StringComparison.OrdinalIgnoreCase));
        var isToastActivated = ToastNotificationManagerCompat.WasCurrentProcessToastActivated()
            || args.Any(a => string.Equals(a, "-ToastActivated", StringComparison.OrdinalIgnoreCase));

        var settingsService = new SettingsService();
        var loadedSettings = settingsService.LoadSettings();
        LocalizationService.Instance.SetLanguage(loadedSettings.Language);
        ThemeService.Instance.SetTheme(loadedSettings.Theme);
        var taskSchedulerService = new TaskSchedulerService();
        var cleanupService = new CleanupService(taskSchedulerService, settingsService);
        var winGetService = new WinGetService();
        var historyService = new HistoryService(settingsService.AppDataDirectory);
        var aiAssistantService = new AiAssistantService();
        var backupService = new BackupService();
        var appUpdateService = new AppUpdateService();

        if (isCleanup)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                await cleanupService.CleanupAsync(deleteSettings: deleteSettingsOnCleanup);
            }
            finally
            {
                Shutdown(0);
            }

            return;
        }

        if (isAutoBackup)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                await RunAutomaticBackupAsync(backupService, settingsService);
            }
            finally
            {
                Shutdown(0);
            }

            return;
        }

        if (isCheckOnly)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                await RunBackgroundCheckAsync(winGetService, settingsService);
            }
            finally
            {
                Shutdown(0);
            }

            return;
        }

        ToastNotificationManagerCompat.OnActivated += OnToastActivatedWhileRunning;

        _mainViewModel = new MainViewModel(
            winGetService,
            settingsService,
            taskSchedulerService,
            cleanupService,
            historyService,
            aiAssistantService,
            backupService,
            appUpdateService);
        _mainWindow = new MainWindow(
            _mainViewModel,
            openedFromToast: isToastActivated,
            openHistoryOnStartup: openHistoryOnStartup,
            openBackupOnStartup: openBackupOnStartup);
        MainWindow = _mainWindow;
        _mainWindow.Show();
    }

    private void OnToastActivatedWhileRunning(ToastNotificationActivatedEventArgsCompat e)
    {
        if (NotificationService.IsClipboardNoticeToastArgument(e.Argument))
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (_mainWindow is null || _mainViewModel is null)
            {
                return;
            }

            if (_mainWindow.WindowState == WindowState.Minimized)
            {
                _mainWindow.WindowState = WindowState.Normal;
            }

            _mainWindow.Activate();
            _mainWindow.Topmost = true;
            _mainWindow.Topmost = false;

            var snapshot = _mainViewModel.SettingsService.LoadLastScan();
            if (snapshot is not null && snapshot.Items.Count > 0)
            {
                _mainViewModel.LoadSnapshot(snapshot);
            }
        });
    }

    private static async Task RunAutomaticBackupAsync(BackupService backupService, SettingsService settingsService)
    {
        try
        {
            var settings = settingsService.LoadSettings();
            if (string.IsNullOrWhiteSpace(settings.AutoBackupFolder))
            {
                return;
            }

            await backupService.RunAutoBackupToFolderAsync(
                settings.AutoBackupFolder,
                includeVersions: settings.AutoBackupIncludeVersions,
                hideSystemComponents: settings.AutoBackupHideSystemComponents).ConfigureAwait(false);
        }
        catch
        {
            // Scheduled background backups fail silently without popping error dialogs.
        }
    }

    private static async Task RunBackgroundCheckAsync(WinGetService winGetService, SettingsService settingsService)
    {
        try
        {
            var settings = settingsService.LoadSettings();
            var scanResult = await winGetService.ScanAsync().ConfigureAwait(false);

            var snapshot = new ScanSnapshot
            {
                ScannedAt = DateTimeOffset.Now,
                Items = scanResult.Updates.Select(u => new ScanSnapshotItem
                {
                    Name = u.Name,
                    Id = u.Id,
                    CurrentVersion = u.CurrentVersion,
                    AvailableVersion = u.AvailableVersion,
                    Source = u.Source,
                    IsPinned = u.IsPinned,
                    PinType = u.PinType,
                    PinnedVersion = u.PinnedVersion
                }).ToList(),
                Pins = scanResult.Pins
            };
            settingsService.SaveLastScan(snapshot);

            var actionable = scanResult.Updates
                .Where(u => !u.IsUpdateBlockedByPin)
                .Where(u => !settings.HideBetaVersions || !BetaVersionFilter.IsPreRelease(u.Id, u.AvailableVersion))
                .ToList();

            if (actionable.Count > 0)
            {
                NotificationService.ShowUpdatesAvailableToast(actionable);
            }
        }
        catch
        {
            // Background checks fail silently without blocking or popping error dialogs.
        }
    }
}
