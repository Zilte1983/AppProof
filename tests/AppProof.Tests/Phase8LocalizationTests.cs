using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AppProof.Models;
using AppProof.Services;
using AppProof.ViewModels;
using AppProof.Views;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace AppProof.Tests;

public partial class Phase8LocalizationTests
{
    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    private sealed class BindingErrorTraceListener : TraceListener
    {
        public List<string> Errors { get; } = [];

        public override void Write(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Errors.Add(message);
            }
        }

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Errors.Add(message);
            }
        }
    }

    [Fact]
    public void LocalizationCatalogs_HaveExactKeyParity_MatchingPlaceholders_AndEverySourceKeyExists()
    {
        var nl = LocalizationService.Instance.DutchStrings;
        var en = LocalizationService.Instance.EnglishStrings;

        Assert.NotEmpty(nl);
        Assert.Equal(nl.Keys.OrderBy(k => k, StringComparer.Ordinal), en.Keys.OrderBy(k => k, StringComparer.Ordinal));

        foreach (var key in nl.Keys)
        {
            Assert.False(string.IsNullOrWhiteSpace(nl[key]), $"Dutch value is empty for key '{key}'.");
            Assert.False(string.IsNullOrWhiteSpace(en[key]), $"English value is empty for key '{key}'.");

            var nlPlaceholders = PlaceholderRegex().Matches(nl[key]).Select(m => m.Value).Distinct().OrderBy(x => x).ToList();
            var enPlaceholders = PlaceholderRegex().Matches(en[key]).Select(m => m.Value).Distinct().OrderBy(x => x).ToList();
            Assert.Equal(nlPlaceholders, enPlaceholders);
        }

        // Verify every localization key referenced anywhere in src/AppProof exists in both catalogs.
        var srcDir = FindSrcAppProofDirectory();
        var referencedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(srcDir, "*.*", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                file.Contains($"{Path.DirectorySeparatorChar}Localization{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var content = File.ReadAllText(file);
            foreach (Match m in TrExtensionRegex().Matches(content))
            {
                referencedKeys.Add(m.Groups["key"].Value);
            }

            foreach (Match m in LocCallRegex().Matches(content))
            {
                referencedKeys.Add(m.Groups["key"].Value);
            }

            foreach (Match m in LanguageOptionKeyRegex().Matches(content))
            {
                referencedKeys.Add(m.Groups["key"].Value);
            }
        }

        Assert.NotEmpty(referencedKeys);
        foreach (var key in referencedKeys)
        {
            Assert.True(nl.ContainsKey(key), $"Missing Dutch translation for referenced key '{key}'.");
            Assert.True(en.ContainsKey(key), $"Missing English translation for referenced key '{key}'.");
        }
    }

    [Fact]
    public void LocalizationService_ResolvesAutoCulture_AndSettingsPersistLanguage()
    {
        Assert.Equal("nl", LocalizationService.ResolveEffectiveLanguage(AppLanguage.Auto, CultureInfo.GetCultureInfo("nl-NL")));
        Assert.Equal("nl", LocalizationService.ResolveEffectiveLanguage(AppLanguage.Auto, CultureInfo.GetCultureInfo("nl-BE")));
        Assert.Equal("en", LocalizationService.ResolveEffectiveLanguage(AppLanguage.Auto, CultureInfo.GetCultureInfo("en-US")));
        Assert.Equal("en", LocalizationService.ResolveEffectiveLanguage(AppLanguage.Auto, CultureInfo.GetCultureInfo("de-DE")));
        Assert.Equal("en", LocalizationService.ResolveEffectiveLanguage(AppLanguage.Auto, CultureInfo.GetCultureInfo("fr-FR")));

        Assert.Equal("nl", LocalizationService.ResolveEffectiveLanguage(AppLanguage.Dutch, CultureInfo.GetCultureInfo("en-US")));
        Assert.Equal("en", LocalizationService.ResolveEffectiveLanguage(AppLanguage.English, CultureInfo.GetCultureInfo("nl-NL")));

        var tempDir = CreateTempDir();
        try
        {
            var settingsService = new SettingsService(tempDir);
            Assert.Equal(AppLanguage.Auto, settingsService.LoadSettings().Language);

            settingsService.SaveSettings(new AppSettings { Language = AppLanguage.English });
            Assert.Equal(AppLanguage.English, settingsService.LoadSettings().Language);

            settingsService.SaveSettings(new AppSettings { Language = AppLanguage.Dutch });
            Assert.Equal(AppLanguage.Dutch, settingsService.LoadSettings().Language);
        }
        finally
        {
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task ServicesAndModels_ProduceProperDutchAndEnglishOutputs()
    {
        var tempDir = CreateTempDir();
        try
        {
            var package = new PackageUpdateItem
            {
                Name = "Git",
                Id = "Git.Git",
                CurrentVersion = "2.55.0",
                AvailableVersion = "2.56.0",
                Source = "winget"
            };
            var details = new PackageDetails
            {
                Id = "Git.Git",
                Version = "2.56.0",
                ReleaseNotesUrl = "https://github.com/git-for-windows/git/releases",
                ReleaseNotes = new string('x', 3100)
            };
            var claudeTool = new LocalAiCliTool(LocalAiCliKind.Claude, "claude");
            var pinInfo = new PackagePinInfo { Name = "Git", Id = "Git.Git", PinType = PinType.Gating, PinnedVersion = "2.*" };
            var historyEntry = new HistoryEntry
            {
                Action = HistoryEntry.ActionRestore,
                AppName = "Git",
                PackageId = "Git.Git",
                FromVersion = "-",
                ToVersion = "2.56.0",
                Success = true,
                RebootRequired = true,
                ExitCode = 3010
            };

            var runner = new Phase8SelfUpdateTests.DummyProcessRunner();
            var settingsService = new SettingsService(tempDir);
            var ts = new TaskSchedulerService(runner);
            var cleanup = new CleanupService(ts, settingsService);

            var updateClient = new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Phase8SelfUpdateTests.BuildSampleReleaseJson("v1.2.0"), Encoding.UTF8, "application/json")
            }));
            var updateService = new AppUpdateService(httpClient: updateClient, currentVersionProvider: () => "1.1.1");

            // Dutch
            LocalizationService.Instance.SetLanguage(AppLanguage.Dutch);
            package.NotifyLanguageChanged();

            Assert.Contains("Beoordeel de risico's", AiAssistantService.BuildWebPrompt(package, details));
            Assert.Contains("alleen-lezen checks", AiAssistantService.BuildTerminalPrompt(package, details));
            Assert.Equal("... [ingekort]", AiAssistantService.TruncationSuffix);
            Assert.Equal("Check op deze pc met Claude (terminal)", claudeTool.MenuLabel);
            Assert.Equal("Herstel", historyEntry.ActionDisplay);
            Assert.Equal("Herstart vereist", historyEntry.StatusDisplay);
            Assert.Equal(HistoryStatusKind.RebootRequired, historyEntry.StatusKind);
            Assert.Equal("Gating (2.*)", pinInfo.PinTypeDisplay);
            Assert.Equal("Niet gepind", package.PinChoiceLabel);
            Assert.Equal("Bijgewerkt", WinGetService.MapUpgradeOutcome(0).StatusText);
            Assert.Contains("Handmatige installatie-checklist", BackupService.BuildManualChecklistText([], DateTimeOffset.Now));
            var nlSchedule = new ScheduleViewModel(ts, settingsService, cleanup, new AppSettings());
            Assert.Equal("Dagelijks", nlSchedule.Frequencies.First(f => f.Frequency == ScheduleFrequency.Daily).Label);
            Assert.Equal("Maandag", nlSchedule.DaysOfWeek.First(d => d.Day == DayOfWeek.Monday).Label);
            Assert.Equal("1 app-update beschikbaar", NotificationService.BuildUpdatesAvailableToastContent([package]).Title);
            Assert.Contains("Plak met Ctrl+V", NotificationService.BuildAiPromptCopiedToastContent("Claude").Body);
            var nlCheck = await updateService.CheckForUpdateAsync();
            Assert.Contains("is beschikbaar", nlCheck.Message);

            // English
            LocalizationService.Instance.SetLanguage(AppLanguage.English);
            package.NotifyLanguageChanged();

            Assert.Contains("Assess the risks", AiAssistantService.BuildWebPrompt(package, details));
            Assert.Contains("read-only checks only", AiAssistantService.BuildTerminalPrompt(package, details));
            Assert.Equal("... [truncated]", AiAssistantService.TruncationSuffix);
            Assert.Equal("Check on this PC with Claude (terminal)", claudeTool.MenuLabel);
            Assert.Equal("Restore", historyEntry.ActionDisplay);
            Assert.Equal("Reboot required", historyEntry.StatusDisplay);
            Assert.Equal(HistoryStatusKind.RebootRequired, historyEntry.StatusKind);
            Assert.Equal("Gating (2.*)", pinInfo.PinTypeDisplay);
            Assert.Equal("Not pinned", package.PinChoiceLabel);
            Assert.Equal("Updated", WinGetService.MapUpgradeOutcome(0).StatusText);
            Assert.Contains("Manual Install Checklist", BackupService.BuildManualChecklistText([], DateTimeOffset.Now));
            var enSchedule = new ScheduleViewModel(ts, settingsService, cleanup, new AppSettings());
            Assert.Equal("Daily", enSchedule.Frequencies.First(f => f.Frequency == ScheduleFrequency.Daily).Label);
            Assert.Equal("Monday", enSchedule.DaysOfWeek.First(d => d.Day == DayOfWeek.Monday).Label);
            Assert.Equal("1 app update available", NotificationService.BuildUpdatesAvailableToastContent([package]).Title);
            Assert.Contains("Paste with Ctrl+V", NotificationService.BuildAiPromptCopiedToastContent("Claude").Body);
            var enCheck = await updateService.CheckForUpdateAsync();
            Assert.Contains("is available", enCheck.Message);
        }
        finally
        {
            LocalizationService.Instance.SetLanguage(AppLanguage.Dutch);
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public void WpfVisualTree_LiveLanguageSwitch_UpdatesMainWindowAndSettingsWindowWithoutBindingErrors()
    {
        WpfTestHost.Run(() =>
        {
            var tempDir = CreateTempDir();
            var installedDir = CreateTempDir();
            var bindingListener = new BindingErrorTraceListener();
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
            PresentationTraceSources.DataBindingSource.Listeners.Add(bindingListener);

            try
            {
                LocalizationService.Instance.SetLanguage(AppLanguage.Dutch);

                var installedExe = Path.Combine(installedDir, "AppProof.exe");
                File.WriteAllBytes(installedExe, [1, 2, 3]);
                File.WriteAllBytes(Path.Combine(installedDir, "unins000.exe"), [4, 5, 6]);

                var runner = new Phase8SelfUpdateTests.DummyProcessRunner();
                var settingsService = new SettingsService(tempDir);
                settingsService.SaveSettings(new AppSettings { AutoScanOnStartup = false, AutoCheckAppUpdates = false, Language = AppLanguage.Dutch });
                var ts = new TaskSchedulerService(runner);
                var cleanup = new CleanupService(ts, settingsService);
                var updateService = new AppUpdateService(processPathProvider: () => installedExe, currentVersionProvider: () => "1.1.0");
                var detectedUpdate = AppUpdateService.ParseReleaseJson(Phase8SelfUpdateTests.BuildSampleReleaseJson("v1.1.1"), "1.1.0")!;

                var mainVm = new MainViewModel(
                    new WinGetService(runner),
                    settingsService,
                    ts,
                    cleanup,
                    appUpdateService: updateService);
                mainVm.LoadSnapshot(new ScanSnapshot
                {
                    Items = [new ScanSnapshotItem { Name = "Git", Id = "Git.Git", CurrentVersion = "2.55.0", AvailableVersion = "2.56.0", Source = "winget" }],
                    Pins = []
                });
                mainVm.SelectedPackage = mainVm.Updates[0];
                mainVm.ApplyDetectedAppUpdate(detectedUpdate);

                var mainWindow = Phase8SelfUpdateTests.CreateOffscreenWindow(new MainWindow(mainVm));
                mainWindow.Show();
                try
                {
                    var settingsVm = new SettingsViewModel(settingsService, mainVm.Settings, updateService, detectedUpdate);
                    var settingsWindow = Phase8SelfUpdateTests.CreateOffscreenWindow(new SettingsWindow(settingsVm));
                    settingsWindow.Show();
                    try
                    {
                        mainWindow.UpdateLayout();
                        settingsWindow.UpdateLayout();

                        var grid = Phase8SelfUpdateTests.FindVisualDescendants<DataGrid>(mainWindow).Single();
                        Assert.Contains(grid.Columns, c => Equals(c.Header, "Naam"));
                        Assert.Contains(grid.Columns, c => Equals(c.Header, "Pakket-ID"));
                        Assert.Equal("Release bekijken", GetButtonText(mainWindow, "BannerOpenReleaseButton"));
                        Assert.Equal("Alles / Niets", GetButtonText(mainWindow, "SelectAllTableButton"));
                        Assert.Equal("Controleer op updates", GetButtonText(settingsWindow, "CheckAppUpdateButton"));

                        var combo = settingsWindow.FindName("LanguageComboBox") as ComboBox;
                        Assert.NotNull(combo);
                        Assert.Equal(AppLanguage.Dutch, combo!.SelectedValue);

                        // Live switch to English
                        settingsVm.SelectedLanguage = AppLanguage.English;
                        mainWindow.UpdateLayout();
                        settingsWindow.UpdateLayout();

                        Assert.Equal(AppLanguage.English, settingsService.LoadSettings().Language);
                        Assert.Equal(AppLanguage.English, combo.SelectedValue);
                        Assert.Contains(grid.Columns, c => Equals(c.Header, "Name"));
                        Assert.Contains(grid.Columns, c => Equals(c.Header, "Package ID"));
                        Assert.Equal("View release", GetButtonText(mainWindow, "BannerOpenReleaseButton"));
                        Assert.Equal("Update now", GetButtonText(mainWindow, "BannerApplyUpdateButton"));
                        Assert.Equal("All / None", GetButtonText(mainWindow, "SelectAllTableButton"));
                        Assert.Equal("All pins", GetButtonText(mainWindow, "AllPinsTableButton"));
                        Assert.Equal("Cancel", GetButtonText(mainWindow, "CancelUpdateTableButton"));
                        Assert.Equal("Check for updates", GetButtonText(settingsWindow, "CheckAppUpdateButton"));
                        Assert.Equal("View release", GetButtonText(settingsWindow, "OpenAppReleaseButton"));
                        Assert.Equal("Available", mainVm.Updates[0].Status);

                        // Live switch back to Dutch
                        settingsVm.SelectedLanguage = AppLanguage.Dutch;
                        mainWindow.UpdateLayout();
                        settingsWindow.UpdateLayout();

                        Assert.Equal(AppLanguage.Dutch, settingsService.LoadSettings().Language);
                        Assert.Equal(AppLanguage.Dutch, combo.SelectedValue);
                        Assert.Contains(grid.Columns, c => Equals(c.Header, "Naam"));
                        Assert.Equal("Controleer op updates", GetButtonText(settingsWindow, "CheckAppUpdateButton"));
                        Assert.Equal("Beschikbaar", mainVm.Updates[0].Status);
                    }
                    finally
                    {
                        settingsWindow.Close();
                    }
                }
                finally
                {
                    mainWindow.Close();
                }

                Assert.Empty(bindingListener.Errors);
            }
            finally
            {
                LocalizationService.Instance.SetLanguage(AppLanguage.Dutch);
                PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingListener);
                CleanupTempDir(tempDir);
                CleanupTempDir(installedDir);
            }
        });
    }

    [Fact]
    public void WpfVisualTree_AllWindows_FitWithoutClippingOrBindingErrors_InDutchAndEnglish()
    {
        WpfTestHost.Run(() =>
        {
            var tempDir = CreateTempDir();
            var installedDir = CreateTempDir();
            var portableDir = CreateTempDir();
            var bindingListener = new BindingErrorTraceListener();
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
            PresentationTraceSources.DataBindingSource.Listeners.Add(bindingListener);

            var allFailures = new List<string>();

            try
            {
                var installedExe = Path.Combine(installedDir, "AppProof.exe");
                File.WriteAllBytes(installedExe, [1, 2, 3]);
                File.WriteAllBytes(Path.Combine(installedDir, "unins000.exe"), [4, 5, 6]);

                var portableExe = Path.Combine(portableDir, "AppProof.exe");
                File.WriteAllBytes(portableExe, [1, 2, 3]);

                var runner = new Phase8SelfUpdateTests.DummyProcessRunner((_, args) =>
                {
                    if (args.Count >= 2 && args[0] == "pin" && args[1] == "list")
                    {
                        return new ProcessResult(
                            0,
                            "Name  Id       Version  Source Pin type Pinned version\n" +
                            "------------------------------------------------------\n" +
                            "Git   Git.Git  2.55.0   winget Blocking \n",
                            string.Empty);
                    }

                    return new ProcessResult(0, string.Empty, string.Empty);
                });

                var settingsService = new SettingsService(tempDir);
                settingsService.SaveSettings(new AppSettings { AutoScanOnStartup = false, AutoCheckAppUpdates = false });
                var ts = new TaskSchedulerService(runner);
                var cleanup = new CleanupService(ts, settingsService);
                var historyService = new HistoryService(tempDir);
                historyService.AppendEntry(new HistoryEntry
                {
                    Action = HistoryEntry.ActionUpdate,
                    AppName = "Git",
                    PackageId = "Git.Git",
                    FromVersion = "2.55.0",
                    ToVersion = "2.56.0",
                    Success = true
                });
                historyService.AppendEntry(new HistoryEntry
                {
                    Action = HistoryEntry.ActionUpdate,
                    AppName = "PowerShell",
                    PackageId = "Microsoft.PowerShell",
                    FromVersion = "7.4.0",
                    ToVersion = "7.5.0",
                    Success = true,
                    RebootRequired = true
                });
                historyService.AppendEntry(new HistoryEntry
                {
                    Action = HistoryEntry.ActionRestore,
                    AppName = "BrokenApp",
                    PackageId = "Broken.App",
                    FromVersion = "-",
                    ToVersion = "1.0.0",
                    Success = false,
                    ExitCode = 1603
                });

                var backupService = new BackupService(runner);
                var wgService = new WinGetService(runner);
                var detectedUpdate = AppUpdateService.ParseReleaseJson(Phase8SelfUpdateTests.BuildSampleReleaseJson("v1.1.1"), "1.1.0")!;

                foreach (var language in new[] { AppLanguage.Dutch, AppLanguage.English })
                {
                    LocalizationService.Instance.SetLanguage(language);
                    var langTag = language == AppLanguage.Dutch ? "NL" : "EN";

                    foreach (var isInstalled in new[] { true, false })
                    {
                        var modeName = isInstalled ? "Installed" : "Portable";
                        var updateService = new AppUpdateService(
                            processPathProvider: () => isInstalled ? installedExe : portableExe,
                            currentVersionProvider: () => "1.1.0");

                        var mainVm = new MainViewModel(
                            wgService,
                            settingsService,
                            ts,
                            cleanup,
                            historyService,
                            backupService: backupService,
                            appUpdateService: updateService);
                        mainVm.LoadSnapshot(new ScanSnapshot
                        {
                            Items =
                            [
                                new ScanSnapshotItem
                                {
                                    Name = "Git",
                                    Id = "Git.Git",
                                    CurrentVersion = "2.55.0",
                                    AvailableVersion = "2.56.0",
                                    Source = "winget"
                                }
                            ],
                            Pins = []
                        });
                        mainVm.Updates[0].IsSelected = true;
                        mainVm.SelectedPackage = mainVm.Updates[0];
                        mainVm.IsLogExpanded = true;
                        mainVm.ApplyDetectedAppUpdate(detectedUpdate);

                        var mainWindow = Phase8SelfUpdateTests.CreateOffscreenWindow(new MainWindow(mainVm));
                        mainWindow.Width = mainWindow.MinWidth;
                        mainWindow.Show();
                        try
                        {
                            mainWindow.UpdateLayout();
                            allFailures.AddRange(Phase8SelfUpdateTests.AuditWindowTextFit(mainWindow, $"MainWindow ({langTag}/{modeName})"));

                            var settingsVm = new SettingsViewModel(settingsService, mainVm.Settings, updateService, detectedUpdate);
                            var settingsWindow = Phase8SelfUpdateTests.CreateOffscreenWindow(new SettingsWindow(settingsVm));
                            settingsWindow.Show();
                            try
                            {
                                settingsWindow.UpdateLayout();
                                allFailures.AddRange(Phase8SelfUpdateTests.AuditWindowTextFit(settingsWindow, $"SettingsWindow ({langTag}/{modeName})"));

                                var langSection = settingsWindow.FindName("LanguageSectionBorder") as Border;
                                var updateSection = settingsWindow.FindName("AppUpdatesSectionBorder") as Border;
                                Assert.NotNull(langSection);
                                Assert.NotNull(updateSection);
                                var updateBottom = updateSection!.TranslatePoint(new Point(0, updateSection.ActualHeight), settingsWindow).Y;
                                if (updateBottom > settingsWindow.ActualHeight - 40)
                                {
                                    allFailures.Add($"SettingsWindow ({langTag}/{modeName}): AppUpdatesSectionBorder clips against bottom bar ({updateBottom:F1} > {settingsWindow.ActualHeight - 40:F1})");
                                }
                            }
                            finally
                            {
                                settingsWindow.Close();
                            }
                        }
                        finally
                        {
                            mainWindow.Close();
                        }
                    }

                    // BackupWindow (Tab 0 & Tab 1)
                    var backupVm = new BackupViewModel(backupService, historyService, _ => { }, () => true);
                    backupVm.ApplyBackupData(
                        new BackupScanResult(
                            [new BackupPackageItem { PackageIdentifier = "Git.Git", Source = "winget", Version = "2.56.0", IsSelected = true }],
                            [new ManualAppEntry { Name = "OBSBOT Center", Reason = Loc.Get("Backup_ReasonNotInWinGet") }],
                            DateTimeOffset.Now),
                        "Test");
                    backupVm.IsLogExpanded = true;
                    var backupWindow = Phase8SelfUpdateTests.CreateOffscreenWindow(new BackupWindow(backupVm, autoScanOnLoad: false));
                    backupWindow.Show();
                    try
                    {
                        backupWindow.UpdateLayout();
                        allFailures.AddRange(Phase8SelfUpdateTests.AuditWindowTextFit(backupWindow, $"BackupWindow ({langTag}/Tab 0)"));

                        var tabControl = backupWindow.FindName("BackupTabControl") as TabControl;
                        Assert.NotNull(tabControl);
                        tabControl!.SelectedIndex = 1;
                        backupWindow.UpdateLayout();
                        allFailures.AddRange(Phase8SelfUpdateTests.AuditWindowTextFit(backupWindow, $"BackupWindow ({langTag}/Tab 1)"));
                    }
                    finally
                    {
                        backupWindow.Close();
                    }

                    // ScheduleWindow (Tab 0 & Tab 1)
                    var scheduleVm = new ScheduleViewModel(ts, settingsService, cleanup, settingsService.LoadSettings());
                    var scheduleWindow = Phase8SelfUpdateTests.CreateOffscreenWindow(new ScheduleWindow(scheduleVm, autoLoadOnLoaded: false));
                    scheduleWindow.Show();
                    try
                    {
                        scheduleWindow.UpdateLayout();
                        allFailures.AddRange(Phase8SelfUpdateTests.AuditWindowTextFit(scheduleWindow, $"ScheduleWindow ({langTag}/Tab 0)"));

                        var planTabs = scheduleWindow.FindName("PlanningTabControl") as TabControl;
                        Assert.NotNull(planTabs);
                        planTabs!.SelectedIndex = 1;
                        scheduleWindow.UpdateLayout();
                        allFailures.AddRange(Phase8SelfUpdateTests.AuditWindowTextFit(scheduleWindow, $"ScheduleWindow ({langTag}/Tab 1)"));

                        var optionsBorder = scheduleWindow.FindName("AutoBackupOptionsBorder") as Border;
                        Assert.NotNull(optionsBorder);
                        var optionsBottom = optionsBorder!.TranslatePoint(new Point(0, optionsBorder.ActualHeight), planTabs).Y;
                        if (optionsBottom > planTabs.ActualHeight - 10)
                        {
                            allFailures.Add($"ScheduleWindow ({langTag}/Tab 1): AutoBackupOptionsBorder clips vertically ({optionsBottom:F1} > {planTabs.ActualHeight - 10:F1})");
                        }
                    }
                    finally
                    {
                        scheduleWindow.Close();
                    }

                    // HistoryWindow (verify text-fit + HistoryStatusTextStyle semantic brush triggers in English too)
                    var historyWindow = Phase8SelfUpdateTests.CreateOffscreenWindow(new HistoryWindow(
                        wgService,
                        historyService,
                        _ => { },
                        () => true,
                        () => Task.CompletedTask));
                    historyWindow.Show();
                    try
                    {
                        historyWindow.UpdateLayout();
                        allFailures.AddRange(Phase8SelfUpdateTests.AuditWindowTextFit(historyWindow, $"HistoryWindow ({langTag})"));

                        var expectedSuccessBrush = Application.Current.TryFindResource("AppProofSuccessBrush") as Brush;
                        var expectedWarningBrush = Application.Current.TryFindResource("AppProofWarningBrush") as Brush;
                        var expectedDangerBrush = Application.Current.TryFindResource("AppProofDangerBrush") as Brush;

                        var succeededText = Loc.Get("History_StatusSucceeded");
                        var rebootText = Loc.Get("History_StatusRebootRequired");
                        var failedText = Loc.Get("History_StatusFailed");

                        var textBlocks = Phase8SelfUpdateTests.FindVisualDescendants<TextBlock>(historyWindow).ToList();
                        Assert.Equal(expectedSuccessBrush, textBlocks.First(tb => tb.Text == succeededText).Foreground);
                        Assert.Equal(expectedWarningBrush, textBlocks.First(tb => tb.Text == rebootText).Foreground);
                        Assert.Equal(expectedDangerBrush, textBlocks.First(tb => tb.Text == failedText).Foreground);
                    }
                    finally
                    {
                        historyWindow.Close();
                    }

                    // AllPinsWindow
                    var allPinsVm = new AllPinsViewModel(
                        wgService,
                        [new PackagePinInfo { Name = "Git", Id = "Git.Git", Version = "2.55.0", Source = "winget", PinType = PinType.Blocking }],
                        _ => { });
                    var allPinsWindow = Phase8SelfUpdateTests.CreateOffscreenWindow(new AllPinsWindow(allPinsVm));
                    allPinsWindow.Show();
                    try
                    {
                        allPinsWindow.UpdateLayout();
                        allFailures.AddRange(Phase8SelfUpdateTests.AuditWindowTextFit(allPinsWindow, $"AllPinsWindow ({langTag})"));
                    }
                    finally
                    {
                        allPinsWindow.Close();
                    }
                }

                Assert.Empty(bindingListener.Errors);
                Assert.True(allFailures.Count == 0, "Bilingual text-fit audit failures:" + Environment.NewLine + string.Join(Environment.NewLine, allFailures));
            }
            finally
            {
                LocalizationService.Instance.SetLanguage(AppLanguage.Dutch);
                PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingListener);
                CleanupTempDir(tempDir);
                CleanupTempDir(installedDir);
                CleanupTempDir(portableDir);
            }
        });
    }

    private static string GetButtonText(Window window, string buttonName)
    {
        var button = window.FindName(buttonName) as Button;
        Assert.NotNull(button);
        if (button!.Content is string s)
        {
            return s;
        }

        if (button.Content is StackPanel sp)
        {
            return sp.Children.OfType<TextBlock>().Last().Text;
        }

        return string.Empty;
    }

    private static string FindSrcAppProofDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "AppProof");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate src/AppProof directory from test base directory.");
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"appproof-l10n-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CleanupTempDir(string dir)
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex PlaceholderRegex();

    [GeneratedRegex(@"\{helpers:Tr\s+(?<key>[A-Za-z0-9_]+)\}")]
    private static partial Regex TrExtensionRegex();

    [GeneratedRegex(@"\bLoc\.(?:Get|Format)\(\s*""(?<key>[A-Za-z0-9_]+)""")]
    private static partial Regex LocCallRegex();

    [GeneratedRegex(@"new\s+LanguageOption\([^,]+,\s*""(?<key>[A-Za-z0-9_]+)""")]
    private static partial Regex LanguageOptionKeyRegex();
}
