using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AppProof.Helpers;
using AppProof.Models;
using AppProof.Services;
using AppProof.ViewModels;
using AppProof.Views;
using Xunit;

namespace AppProof.Tests;

public class Phase8BackupAndToolbarTests
{
    private sealed class ControlledProcessRunner : IProcessRunner
    {
        public List<IReadOnlyList<string>> Invocations { get; } = [];
        public Func<IReadOnlyList<string>, Action<string>?, CancellationToken, Task<ProcessResult>> Handler { get; set; }
            = (_, _, _) => Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));

        public Task<ProcessResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            Action<string>? onOutputLine = null,
            bool killOnCancel = true,
            CancellationToken cancellationToken = default)
        {
            Invocations.Add(arguments.ToList());
            return Handler(arguments, onOutputLine, cancellationToken);
        }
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
    public void ParseBackupJson_And_SaveBackupFile_RoundTripsWinGetSchemaAndManualApps()
    {
        var tempDir = CreateTempDir();
        try
        {
            var packages = new List<BackupPackageItem>
            {
                new() { PackageIdentifier = "Git.Git", Source = "winget", Version = "2.56.0", IsSelected = true },
                new() { PackageIdentifier = "BlenderFoundation.Blender", Source = "winget", Version = "4.4.0", IsSelected = true },
                new() { PackageIdentifier = "Microsoft.VCRedist.2015+.x64", Source = "winget", Version = "14.40.0", IsSystemComponent = true, IsSelected = false }
            };

            var manualApps = new List<ManualAppEntry>
            {
                new() { Name = "OBSBOT Center 2.0.10", Reason = "Niet beschikbaar in WinGet" },
                new() { Name = "Windows Driver Package - AMD", Reason = "Niet beschikbaar in WinGet", IsSystemOrDriverNoise = true }
            };

            var withVersionsPath = Path.Combine(tempDir, "backup-with-versions.json");
            BackupService.SaveBackupFile(withVersionsPath, packages.Where(p => p.IsSelected), manualApps, includeVersions: true);

            var loadedWithVersions = BackupService.LoadBackupFile(withVersionsPath);
            Assert.Equal(2, loadedWithVersions.WinGetPackages.Count);
            Assert.Equal("BlenderFoundation.Blender", loadedWithVersions.WinGetPackages[0].PackageIdentifier);
            Assert.Equal("4.4.0", loadedWithVersions.WinGetPackages[0].Version);
            Assert.Equal("Git.Git", loadedWithVersions.WinGetPackages[1].PackageIdentifier);
            Assert.Equal("2.56.0", loadedWithVersions.WinGetPackages[1].Version);

            Assert.Equal(2, loadedWithVersions.ManualApps.Count);
            Assert.Contains(loadedWithVersions.ManualApps, m => m.Name == "OBSBOT Center 2.0.10" && !m.IsSystemOrDriverNoise);
            Assert.Contains(loadedWithVersions.ManualApps, m => m.Name == "Windows Driver Package - AMD" && m.IsSystemOrDriverNoise);

            // Also verify includeVersions: false omits exact versions so restore gets latest
            var withoutVersionsPath = Path.Combine(tempDir, "backup-latest.json");
            BackupService.SaveBackupFile(withoutVersionsPath, packages.Where(p => p.IsSelected), manualApps, includeVersions: false);

            var loadedLatest = BackupService.LoadBackupFile(withoutVersionsPath);
            Assert.All(loadedLatest.WinGetPackages, p =>
            {
                Assert.Equal(string.Empty, p.Version);
                Assert.Equal("Nieuwste", p.VersionDisplay);
            });
        }
        finally
        {
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public void ParseSkippedManualApps_ExtractsBilingualNotices_Deduplicates_AndFlagsDriverNoise()
    {
        var output = string.Join(Environment.NewLine,
        [
            "Installed package is not available from any source: OBSBOT Center 2.0.10",
            "Installed package is not available from any source: Windows Driver Package - Advanced Micro Devices (AMDKMPFD)",
            "Installed package is not available from any source: OBSBOT Center 2.0.10",
            "Geïnstalleerd pakket is niet beschikbaar vanuit een bron: Microsoft Office LTSC 2024",
            "Geinstalleerd pakket is niet beschikbaar: GBT_Performance_Library",
            "   \\  Some progress spinner line"
        ]);

        var parsed = BackupService.ParseSkippedManualApps(output);

        Assert.Equal(4, parsed.Count);
        Assert.Contains(parsed, m => m.Name == "OBSBOT Center 2.0.10" && !m.IsSystemOrDriverNoise);
        Assert.Contains(parsed, m => m.Name == "Microsoft Office LTSC 2024" && !m.IsSystemOrDriverNoise);
        Assert.Contains(parsed, m => m.Name.Contains("Windows Driver Package") && m.IsSystemOrDriverNoise);
        Assert.Contains(parsed, m => m.Name == "GBT_Performance_Library" && m.IsSystemOrDriverNoise);
    }

    [Fact]
    public async Task BackupService_ScanAndInstall_HandlesAllExitCodesAndTempCleanup()
    {
        string? observedTempFile = null;
        var runner = new ControlledProcessRunner
        {
            Handler = (args, _, _) =>
            {
                if (args[0] == "export")
                {
                    var outputIdx = args.ToList().IndexOf("-o") + 1;
                    observedTempFile = args[outputIdx];
                    var sampleJson = """
                    {
                      "$schema": "https://aka.ms/winget-packages.schema.2.0.json",
                      "Sources": [
                        {
                          "Packages": [
                            { "PackageIdentifier": "Git.Git", "Version": "2.56.0" },
                            { "PackageIdentifier": "Microsoft.VCLibs.140.00", "Version": "14.0.33519.0" }
                          ],
                          "SourceDetails": {
                            "Name": "winget",
                            "Argument": "https://cdn.winget.microsoft.com/cache",
                            "Identifier": "Microsoft.Winget.Source_8wekyb3d8bbwe",
                            "Type": "Microsoft.PreIndexed.Package"
                          }
                        }
                      ]
                    }
                    """;
                    File.WriteAllText(observedTempFile, sampleJson, Encoding.UTF8);
                    return Task.FromResult(new ProcessResult(
                        0,
                        "Installed package is not available from any source: Custom Studio App\n" +
                        "Installed package is not available from any source: Windows Driver Package - Realtek",
                        string.Empty));
                }

                if (args[0] == "install" && args.Contains("Git.Git"))
                {
                    Assert.Contains("--exact", args);
                    Assert.Contains("--silent", args);
                    Assert.DoesNotContain("--allow-reboot", args);
                    Assert.Contains("--version", args);
                    Assert.Contains("2.56.0", args);
                    return Task.FromResult(new ProcessResult(0, "Successfully installed", string.Empty));
                }

                if (args[0] == "install" && args.Contains("Reboot.App"))
                {
                    return Task.FromResult(new ProcessResult(3010, "Reboot required", string.Empty));
                }

                if (args[0] == "install" && args.Contains("Already.App"))
                {
                    return Task.FromResult(new ProcessResult(-1978335189, "Found an existing package already installed.", string.Empty));
                }

                if (args[0] == "install" && args.Contains("Broken.App"))
                {
                    return Task.FromResult(new ProcessResult(1603, string.Empty, "Fatal installer error"));
                }

                return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
            }
        };

        var service = new BackupService(runner);

        var scan = await service.ScanInstalledAppsAsync(includeVersions: true);
        Assert.NotNull(observedTempFile);
        Assert.False(File.Exists(observedTempFile)); // Temp file cleaned up!

        Assert.Equal(2, scan.WinGetPackages.Count);
        var git = scan.WinGetPackages.Single(p => p.PackageIdentifier == "Git.Git");
        var vclibs = scan.WinGetPackages.Single(p => p.PackageIdentifier == "Microsoft.VCLibs.140.00");
        Assert.False(git.IsSystemComponent);
        Assert.True(git.IsSelected);
        Assert.True(vclibs.IsSystemComponent);
        Assert.False(vclibs.IsSelected);

        Assert.Equal(2, scan.ManualApps.Count);

        var okOutcome = await service.InstallPackageFromBackupAsync(git, useSavedVersion: true);
        Assert.True(okOutcome.Succeeded);
        Assert.Equal("Geïnstalleerd", okOutcome.StatusText);

        var rebootOutcome = await service.InstallPackageFromBackupAsync(new BackupPackageItem { PackageIdentifier = "Reboot.App" }, useSavedVersion: false);
        Assert.True(rebootOutcome.Succeeded);
        Assert.True(rebootOutcome.RequiresReboot);
        Assert.Equal("Herstart nodig", rebootOutcome.StatusText);

        var alreadyOutcome = await service.InstallPackageFromBackupAsync(new BackupPackageItem { PackageIdentifier = "Already.App" }, useSavedVersion: false);
        Assert.True(alreadyOutcome.Succeeded);
        Assert.True(alreadyOutcome.AlreadyInstalled);
        Assert.Equal("Al aanwezig", alreadyOutcome.StatusText);

        var failOutcome = await service.InstallPackageFromBackupAsync(new BackupPackageItem { PackageIdentifier = "Broken.App" }, useSavedVersion: false);
        Assert.False(failOutcome.Succeeded);
        Assert.Contains("1603", failOutcome.StatusText);
        Assert.False(string.IsNullOrWhiteSpace(failOutcome.ErrorSummary));
    }

    [Fact]
    public Task BackupViewModel_Filters_SaveLoad_AndRestoreLogsHistoryCleanly()
    {
        return WpfTestHost.RunAsync(async () =>
        {
            var tempDir = CreateTempDir();
            try
            {
                var runner = new ControlledProcessRunner
                {
                    Handler = (args, _, _) =>
                    {
                        if (args[0] == "export")
                        {
                            var outFile = args[args.ToList().IndexOf("-o") + 1];
                            File.WriteAllText(outFile, """
                            {
                              "Sources": [
                                {
                                  "Packages": [
                                    { "PackageIdentifier": "Git.Git", "Version": "2.56.0" },
                                    { "PackageIdentifier": "7zip.7zip", "Version": "24.09" },
                                    { "PackageIdentifier": "Microsoft.UI.Xaml.2.8", "Version": "8.2310.30001.0" }
                                  ],
                                  "SourceDetails": { "Name": "winget" }
                                }
                              ]
                            }
                            """, Encoding.UTF8);
                            return Task.FromResult(new ProcessResult(
                                0,
                                "Installed package is not available from any source: Office 2024\n" +
                                "Installed package is not available from any source: Realtek Audio Driver",
                                string.Empty));
                        }

                        if (args[0] == "install" && args.Contains("Git.Git"))
                        {
                            return Task.FromResult(new ProcessResult(0, "Successfully installed", string.Empty));
                        }

                        if (args[0] == "install" && args.Contains("7zip.7zip"))
                        {
                            return Task.FromResult(new ProcessResult(-1978335189, "Already installed", string.Empty));
                        }

                        return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
                    }
                };

                var historyService = new HistoryService(tempDir);
                var backupService = new BackupService(runner);
                var vm = new BackupViewModel(backupService, historyService, _ => { }, () => true);

                await vm.ScanPcAsync();

                // Default filters hide Microsoft.UI.Xaml.2.8 and Realtek Audio Driver
                Assert.Equal(2, vm.VisibleWinGetCount);
                Assert.Equal(2, vm.SelectedWinGetCount);
                Assert.Equal("Installeer selectie (2)", vm.RestoreButtonText);
                Assert.Equal("Automatisch (WinGet) — 2", vm.WinGetTabHeader);
                Assert.Equal(1, vm.VisibleManualCount);
                Assert.Equal("Handmatige checklist — 1", vm.ManualTabHeader);

                // Toggling HideSystemComponents reveals Microsoft.UI.Xaml.2.8 (unchecked by default)
                vm.HideSystemComponents = false;
                Assert.Equal(3, vm.VisibleWinGetCount);
                Assert.Equal(2, vm.SelectedWinGetCount);
                vm.HideSystemComponents = true;

                // Toggling HideDriverNoise reveals Realtek Audio Driver
                vm.HideDriverNoise = false;
                Assert.Equal(2, vm.VisibleManualCount);
                vm.HideDriverNoise = true;

                // ToggleSelectAll flips all visible off, then back on
                vm.ToggleSelectAllWinGetCommand.Execute(null);
                Assert.Equal(0, vm.SelectedWinGetCount);
                vm.ToggleSelectAllWinGetCommand.Execute(null);
                Assert.Equal(2, vm.SelectedWinGetCount);

                // Save checklist to .txt
                var checklistPath = Path.Combine(tempDir, "checklist.txt");
                var checklistCount = vm.SaveChecklistToFile(checklistPath);
                Assert.Equal(1, checklistCount);
                var checklistText = File.ReadAllText(checklistPath, Encoding.UTF8);
                Assert.Contains("[ ] Office 2024", checklistText);
                Assert.DoesNotContain("Realtek", checklistText);

                // Save & reload JSON backup
                var backupPath = Path.Combine(tempDir, "my-backup.json");
                var (savedPkgCount, savedManualCount) = vm.SaveBackupToFile(backupPath);
                Assert.Equal(2, savedPkgCount);
                Assert.Equal(2, savedManualCount);

                // Restore selected (Git installs, 7-Zip already present)
                await vm.RestoreSelectedAsync();
                Assert.True(vm.NeedsMainRefresh);
                Assert.Equal("Geïnstalleerd", vm.WinGetPackages.Single(p => p.PackageIdentifier == "Git.Git").Status);
                Assert.Equal("Al aanwezig", vm.WinGetPackages.Single(p => p.PackageIdentifier == "7zip.7zip").Status);

                // HistoryService logged Git.Git with ActionRestore (and NOT already-installed 7-Zip)
                var history = historyService.LoadHistory();
                var entry = Assert.Single(history);
                Assert.Equal(HistoryEntry.ActionRestore, entry.Action);
                Assert.Equal("Git.Git", entry.PackageId);
                Assert.True(entry.Success);
                Assert.False(entry.CanRollback);
            }
            finally
            {
                CleanupTempDir(tempDir);
            }
        });
    }

    [Fact]
    public void WpfVisualTree_MainWindowToolbarRefinement_SymmetricalActionBar_AndBackupWindowBothTabs()
    {
        WpfTestHost.Run(() =>
        {
            var tempDir = CreateTempDir();
            var bindingListener = new BindingErrorTraceListener();
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
            PresentationTraceSources.DataBindingSource.Listeners.Add(bindingListener);

            try
            {
                var runner = new ControlledProcessRunner();
                var wg = new WinGetService(runner);
                var settings = new SettingsService(tempDir);
                settings.SaveSettings(new AppSettings { AutoScanOnStartup = false });
                var ts = new TaskSchedulerService(runner);
                var cleanup = new CleanupService(ts, settings);
                var history = new HistoryService(tempDir);
                var backup = new BackupService(runner);
                var vm = new MainViewModel(wg, settings, ts, cleanup, history, backupService: backup);

                var mainWindow = new MainWindow(vm)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -20000,
                    Top = -20000,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Opacity = 0
                };
                mainWindow.Show();
                try
                {
                    mainWindow.UpdateLayout();

                    // 1. Top toolbar has Back-up, Geschiedenis, Planning
                    var backupBtn = mainWindow.FindName("BackupToolbarButton") as Button;
                    var historyBtn = mainWindow.FindName("HistoryToolbarButton") as Button;
                    var planningBtn = mainWindow.FindName("PlanningToolbarButton") as Button;
                    Assert.NotNull(backupBtn);
                    Assert.NotNull(historyBtn);
                    Assert.NotNull(planningBtn);

                    Assert.Equal("Back-up", GetButtonLabelText(backupBtn!));
                    Assert.Equal("Geschiedenis", GetButtonLabelText(historyBtn!));
                    Assert.Equal("Planning", GetButtonLabelText(planningBtn!));

                    // 2. Table action bar has symmetrical 10px left/right margins, Alle pins next to Alles/Niets, and widened Annuleren (116px)
                    var actionBarBorder = mainWindow.FindName("TableActionBarBorder") as Border;
                    var selectAllBtn = mainWindow.FindName("SelectAllTableButton") as Button;
                    var allPinsBtn = mainWindow.FindName("AllPinsTableButton") as Button;
                    var updateSelectedBtn = mainWindow.FindName("UpdateSelectedTableButton") as Button;
                    var cancelBtn = mainWindow.FindName("CancelUpdateTableButton") as Button;

                    Assert.NotNull(actionBarBorder);
                    Assert.NotNull(selectAllBtn);
                    Assert.NotNull(allPinsBtn);
                    Assert.NotNull(updateSelectedBtn);
                    Assert.NotNull(cancelBtn);

                    Assert.Equal("Alles / Niets", GetButtonLabelText(selectAllBtn!));
                    Assert.Equal("Alle pins", GetButtonLabelText(allPinsBtn!));
                    Assert.Equal("Annuleren", GetButtonLabelText(cancelBtn!));
                    Assert.Equal(116d, cancelBtn!.Width);

                    // Verify exact symmetrical left & right margins inside TableActionBarBorder (10px each!)
                    var selectAllLeft = selectAllBtn!.TranslatePoint(new Point(0, 0), actionBarBorder!).X;
                    var cancelRight = cancelBtn.TranslatePoint(new Point(cancelBtn.ActualWidth, 0), actionBarBorder!).X;
                    var rightMargin = actionBarBorder!.ActualWidth - cancelRight;
                    Assert.InRange(selectAllLeft, 9.0, 11.0);
                    Assert.InRange(rightMargin, 9.0, 11.0);
                    Assert.InRange(Math.Abs(selectAllLeft - rightMargin), 0.0, 1.5);

                    // Verify Alle pins sits cleanly 8px to the right of Alles / Niets
                    var allPinsLeft = allPinsBtn!.TranslatePoint(new Point(0, 0), actionBarBorder).X;
                    var gap = allPinsLeft - (selectAllLeft + selectAllBtn.ActualWidth);
                    Assert.InRange(gap, 7.0, 9.0);

                    // Verify no text clipping on Annuleren, Instellingen, Back-up, Alle pins
                    AssertButtonTextFitsCleanly(cancelBtn);
                    AssertButtonTextFitsCleanly(planningBtn!);
                    AssertButtonTextFitsCleanly(backupBtn!);
                    AssertButtonTextFitsCleanly(allPinsBtn);
                    AssertButtonTextFitsCleanly(selectAllBtn);

                    // 3. BackupWindow renders both tabs cleanly with smooth column resize and zero binding errors
                    var backupVm = new BackupViewModel(backup, history, _ => { }, () => true);
                    backupVm.ApplyBackupData(
                        new BackupScanResult(
                            [new BackupPackageItem { PackageIdentifier = "Git.Git", Source = "winget", Version = "2.56.0", IsSelected = true }],
                            [new ManualAppEntry { Name = "OBSBOT Center", Reason = "Niet beschikbaar in WinGet" }],
                            DateTimeOffset.Now),
                        "Test");

                    var backupWindow = new BackupWindow(backupVm, autoScanOnLoad: false)
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -20000,
                        Top = -20000,
                        ShowInTaskbar = false,
                        ShowActivated = false,
                        Opacity = 0
                    };
                    backupWindow.Show();
                    try
                    {
                        backupWindow.UpdateLayout();

                        var tabControl = backupWindow.FindName("BackupTabControl") as TabControl;
                        Assert.NotNull(tabControl);
                        Assert.Equal(2, tabControl!.Items.Count);

                        foreach (var tabItem in tabControl.Items.OfType<TabItem>())
                        {
                            var tabBorder = tabItem.Template.FindName("TabBorder", tabItem) as Border;
                            Assert.NotNull(tabBorder);
                            Assert.True(tabBorder!.ActualWidth >= tabItem.ActualWidth - 0.5,
                                $"TabItem '{tabItem.Header}' border ({tabBorder.ActualWidth:F1}) should not be clipped inside TabItem ({tabItem.ActualWidth:F1})");
                        }

                        // Tab 1 DataGrid
                        var wingetGrid = backupWindow.FindName("WinGetBackupDataGrid") as DataGrid;
                        Assert.NotNull(wingetGrid);
                        Assert.True(DataGridColumnResizeBehavior.GetEnableSmoothResize(wingetGrid!));
                        Assert.Equal(5, wingetGrid.Columns.Count);

                        // Switch to Tab 2 and verify Manual DataGrid
                        tabControl.SelectedIndex = 1;
                        backupWindow.UpdateLayout();

                        var manualGrid = backupWindow.FindName("ManualAppsDataGrid") as DataGrid;
                        Assert.NotNull(manualGrid);
                        Assert.True(DataGridColumnResizeBehavior.GetEnableSmoothResize(manualGrid!));
                        Assert.Equal(2, manualGrid.Columns.Count);

                        // Switch back to Tab 1 and verify Installeer selectie button fits cleanly
                        tabControl.SelectedIndex = 0;
                        backupWindow.UpdateLayout();
                        var installBtn = backupWindow.FindName("InstallSelectedBackupButton") as Button;
                        Assert.NotNull(installBtn);
                        AssertButtonTextFitsCleanly(installBtn!);
                    }
                    finally
                    {
                        backupWindow.Close();
                    }

                    // 4. ScheduleWindow renders both Planning tabs (Updatecontrole + Automatische back-up) cleanly
                    var scheduleVm = new ScheduleViewModel(ts, settings, cleanup, settings.LoadSettings());
                    var scheduleWindow = new ScheduleWindow(scheduleVm, autoLoadOnLoaded: false)
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -20000,
                        Top = -20000,
                        ShowInTaskbar = false,
                        ShowActivated = false,
                        Opacity = 0
                    };
                    scheduleWindow.Show();
                    try
                    {
                        scheduleWindow.UpdateLayout();
                        var planTabs = scheduleWindow.FindName("PlanningTabControl") as TabControl;
                        Assert.NotNull(planTabs);
                        Assert.Equal(2, planTabs!.Items.Count);
                        foreach (var tabItem in planTabs.Items.OfType<TabItem>())
                        {
                            var tabBorder = tabItem.Template.FindName("TabBorder", tabItem) as Border;
                            Assert.NotNull(tabBorder);
                            Assert.True(tabBorder!.ActualWidth >= tabItem.ActualWidth - 0.5);
                        }

                        planTabs.SelectedIndex = 1;
                        scheduleWindow.UpdateLayout();
                        Assert.NotNull(scheduleWindow.FindName("AutoBackupFolderTextBox") as TextBox);
                        var optionsBorder = scheduleWindow.FindName("AutoBackupOptionsBorder") as Border;
                        Assert.NotNull(optionsBorder);
                        var optionsBottom = optionsBorder!.TranslatePoint(new Point(0, optionsBorder.ActualHeight), planTabs).Y;
                        Assert.True(optionsBottom <= planTabs.ActualHeight - 10,
                            $"AutoBackupOptionsBorder bottom ({optionsBottom:F1}) clips past PlanningTabControl height ({planTabs.ActualHeight:F1})!");
                    }
                    finally
                    {
                        scheduleWindow.Close();
                    }

                    Assert.Empty(bindingListener.Errors);
                }
                finally
                {
                    mainWindow.Close();
                }
            }
            finally
            {
                PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingListener);
                CleanupTempDir(tempDir);
            }
        });
    }

    [Fact]
    public void ExcludeAppsCoveredByWinGet_RemovesDuplicatesLikeZedAndVersionedIds_AndFiltersDutchBuiltInWindowsNoise()
    {
        var wingetPackages = new List<BackupPackageItem>
        {
            new() { PackageIdentifier = "ZedIndustries.Zed" },
            new() { PackageIdentifier = "Anjok07.UltimateVocalRemover" },
            new() { PackageIdentifier = "Sidekick-Poe.Sidekick" },
            new() { PackageIdentifier = "Microsoft.Edge" },
            new() { PackageIdentifier = "Microsoft.OneDrive" },
            new() { PackageIdentifier = "OpenJS.NodeJS.24" }
        };

        var rawSkippedOutput = string.Join(Environment.NewLine,
        [
            "Installed package is not available from any source: Zed",
            "Installed package is not available from any source: Anjok07.UltimateVocalRemover 5.6.1",
            "Installed package is not available from any source: Sidekick-Poe.Sidekick 26.10.21.01",
            "Installed package is not available from any source: Microsoft Edge",
            "Installed package is not available from any source: OneDrive",
            "Installed package is not available from any source: OBSBOT Center",
            "Installed package is not available from any source: Google Chrome",
            "Installed package is not available from any source: Stremio versie 5.0.28",
            "Installed package is not available from any source: Knipprogramma",
            "Installed package is not available from any source: Windows Rekenmachine",
            "Installed package is not available from any source: Uitbreiding voor HEIF-afbeeldingen",
            "Installed package is not available from any source: Widgets Platform Runtime"
        ]);

        var parsed = BackupService.ParseSkippedManualApps(rawSkippedOutput);
        var deduplicated = BackupService.ExcludeAppsCoveredByWinGet(parsed, wingetPackages);

        // Must NOT contain duplicates already covered by WinGet
        Assert.DoesNotContain(deduplicated, m => m.Name == "Zed");
        Assert.DoesNotContain(deduplicated, m => m.Name.StartsWith("Anjok07.UltimateVocalRemover", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(deduplicated, m => m.Name.StartsWith("Sidekick-Poe.Sidekick", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(deduplicated, m => m.Name == "Microsoft Edge");
        Assert.DoesNotContain(deduplicated, m => m.Name == "OneDrive");

        // Must KEEP real manual apps as non-noise
        Assert.Contains(deduplicated, m => m.Name == "OBSBOT Center" && !m.IsSystemOrDriverNoise);
        Assert.Contains(deduplicated, m => m.Name == "Google Chrome" && !m.IsSystemOrDriverNoise);
        Assert.Contains(deduplicated, m => m.Name == "Stremio versie 5.0.28" && !m.IsSystemOrDriverNoise);

        // Built-in Dutch Windows apps & codecs must be flagged as system/driver noise
        Assert.Contains(deduplicated, m => m.Name == "Knipprogramma" && m.IsSystemOrDriverNoise);
        Assert.Contains(deduplicated, m => m.Name == "Windows Rekenmachine" && m.IsSystemOrDriverNoise);
        Assert.Contains(deduplicated, m => m.Name == "Uitbreiding voor HEIF-afbeeldingen" && m.IsSystemOrDriverNoise);
        Assert.Contains(deduplicated, m => m.Name == "Widgets Platform Runtime" && m.IsSystemOrDriverNoise);
    }

    [Fact]
    public async Task ScheduledAutoBackup_WritesAndOverwritesFixedFolderFiles_AndScheduleViewModelValidatesFolder()
    {
        var tempDir = CreateTempDir();
        var backupFolder = Path.Combine(tempDir, "MijnBackups");
        try
        {
            var runNumber = 0;
            var createdXmls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            var runner = new ControlledProcessRunner
            {
                Handler = (args, _, _) =>
                {
                    if (args[0] == "export")
                    {
                        runNumber++;
                        var outFile = args[args.ToList().IndexOf("-o") + 1];
                        var packagesJson = runNumber == 1
                            ? """
                              { "PackageIdentifier": "Git.Git", "Version": "2.56.0" },
                              { "PackageIdentifier": "ZedIndustries.Zed", "Version": "1.32.0" },
                              { "PackageIdentifier": "Microsoft.VCLibs.14", "Version": "14.0" }
                              """
                            : """
                              { "PackageIdentifier": "Git.Git", "Version": "2.57.0" }
                              """;

                        File.WriteAllText(outFile, $$"""
                        {
                          "Sources": [
                            {
                              "Packages": [ {{packagesJson}} ],
                              "SourceDetails": { "Name": "winget" }
                            }
                          ]
                        }
                        """, Encoding.UTF8);

                        var skipped = runNumber == 1
                            ? "Installed package is not available from any source: Zed\n" +
                              "Installed package is not available from any source: OBSBOT Center\n" +
                              "Installed package is not available from any source: Knipprogramma"
                            : "Installed package is not available from any source: Office 2024";

                        return Task.FromResult(new ProcessResult(0, skipped, string.Empty));
                    }

                    if (args[0] == "/Create")
                    {
                        var tn = args[args.ToList().IndexOf("/TN") + 1];
                        var xmlPath = args[args.ToList().IndexOf("/XML") + 1];
                        createdXmls[tn] = File.ReadAllText(xmlPath, Encoding.Unicode);
                        return Task.FromResult(new ProcessResult(0, "SUCCESS", string.Empty));
                    }

                    if (args[0] == "/Query")
                    {
                        var tn = args[args.ToList().IndexOf("/TN") + 1];
                        if (createdXmls.TryGetValue(tn, out var xml))
                        {
                            return Task.FromResult(new ProcessResult(0, xml, string.Empty));
                        }

                        return Task.FromResult(new ProcessResult(1, string.Empty, "Not found"));
                    }

                    if (args[0] == "/Delete")
                    {
                        var tn = args[args.ToList().IndexOf("/TN") + 1];
                        createdXmls.Remove(tn);
                        return Task.FromResult(new ProcessResult(0, "DELETED", string.Empty));
                    }

                    return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
                }
            };

            // 1. Run automatic backup twice -> second run overwrites cleanly reflecting uninstalled/updated apps
            var backupService = new BackupService(runner);
            var first = await backupService.RunAutoBackupToFolderAsync(backupFolder, includeVersions: false, hideSystemComponents: true);
            Assert.Equal(Path.Combine(backupFolder, BackupService.DefaultAutoBackupFileName), first.JsonPath);
            Assert.Equal(Path.Combine(backupFolder, BackupService.DefaultAutoChecklistFileName), first.ChecklistPath);
            Assert.Equal(2, first.PackageCount); // Microsoft.VCLibs.14 hidden
            Assert.Equal(1, first.ManualCount);  // Zed deduplicated, Knipprogramma noise filtered, OBSBOT Center kept
            Assert.Contains("[ ] OBSBOT Center", File.ReadAllText(first.ChecklistPath, Encoding.UTF8));

            var second = await backupService.RunAutoBackupToFolderAsync(backupFolder, includeVersions: true, hideSystemComponents: true);
            Assert.Equal(1, second.PackageCount);
            var reloaded = BackupService.LoadBackupFile(second.JsonPath);
            var singlePkg = Assert.Single(reloaded.WinGetPackages);
            Assert.Equal("Git.Git", singlePkg.PackageIdentifier);
            Assert.Equal("2.57.0", singlePkg.Version);
            Assert.Contains("[ ] Office 2024", File.ReadAllText(second.ChecklistPath, Encoding.UTF8));
            Assert.DoesNotContain("OBSBOT Center", File.ReadAllText(second.ChecklistPath, Encoding.UTF8));

            // 2. ScheduleViewModel validates missing folder and saves both tasks cleanly
            var settingsService = new SettingsService(tempDir);
            var taskScheduler = new TaskSchedulerService(runner);
            var cleanupService = new CleanupService(taskScheduler, settingsService);
            var settings = settingsService.LoadSettings();

            var scheduleVm = new ScheduleViewModel(taskScheduler, settingsService, cleanupService, settings)
            {
                SelectedFrequency = ScheduleFrequency.Daily,
                SelectedHour = 9,
                SelectedMinute = 30,
                SelectedBackupFrequency = ScheduleFrequency.Weekly,
                SelectedBackupWeeklyDay = DayOfWeek.Sunday,
                SelectedBackupHour = 21,
                SelectedBackupMinute = 0,
                AutoBackupFolder = string.Empty
            };

            // Must refuse to save backup schedule without a folder
            await scheduleVm.SaveAsync();
            Assert.False(scheduleVm.SettingsSaved);
            Assert.Contains("back-upmap", scheduleVm.StatusMessage, StringComparison.OrdinalIgnoreCase);

            // Provide valid folder -> saves both AppProofCheck (--check-only) and AppProofBackup (--auto-backup)
            scheduleVm.AutoBackupFolder = backupFolder;
            scheduleVm.AutoBackupIncludeVersions = true;
            await scheduleVm.SaveAsync();
            Assert.True(scheduleVm.SettingsSaved);

            Assert.True(createdXmls.ContainsKey(TaskSchedulerService.TaskName));
            Assert.True(createdXmls.ContainsKey(TaskSchedulerService.BackupTaskName));
            Assert.Contains("--check-only", createdXmls[TaskSchedulerService.TaskName]);
            Assert.Contains("--auto-backup", createdXmls[TaskSchedulerService.BackupTaskName]);
            Assert.Contains("<RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>", createdXmls[TaskSchedulerService.BackupTaskName]);

            var persisted = settingsService.LoadSettings();
            Assert.Equal(backupFolder, persisted.AutoBackupFolder);
            Assert.True(persisted.AutoBackupIncludeVersions);

            // Cleanup removes BOTH tasks cleanly
            var cleanRes = await cleanupService.CleanupAsync(deleteSettings: false);
            Assert.True(cleanRes.Succeeded);
            Assert.Empty(createdXmls);
        }
        finally
        {
            CleanupTempDir(tempDir);
        }
    }

    [Fact]
    public async Task WinGetService_ScanAsync_RunsUpgradeBeforePinList_WithDisableInteractivity()
    {
        var activeCount = 0;
        var maxConcurrent = 0;
        var order = new List<string>();
        var runner = new ControlledProcessRunner
        {
            Handler = async (args, _, _) =>
            {
                var current = Interlocked.Increment(ref activeCount);
                maxConcurrent = Math.Max(maxConcurrent, current);
                order.Add(args[0]);
                await Task.Delay(25);
                Interlocked.Decrement(ref activeCount);

                if (args[0] == "upgrade")
                {
                    Assert.Contains("--disable-interactivity", args);
                    Assert.Contains("--accept-source-agreements", args);
                    return new ProcessResult(0,
                        "Name  Id       Version  Available  Source\n" +
                        "-----------------------------------------\n" +
                        "Git   Git.Git  2.55.0   2.56.0     winget\n",
                        string.Empty);
                }

                if (args[0] == "pin")
                {
                    Assert.Contains("--disable-interactivity", args);
                    return new ProcessResult(0, "There are no pins configured.\n", string.Empty);
                }

                return new ProcessResult(0, string.Empty, string.Empty);
            }
        };

        var service = new WinGetService(runner);
        var result = await service.ScanAsync();

        Assert.Equal(1, maxConcurrent);
        Assert.Equal(["upgrade", "pin"], order);
        Assert.Single(result.Updates);
    }

    [Fact]
    public async Task ProcessRunner_ClosesStandardInput_SoInteractivePromptNeverHangs()
    {
        var runner = new ProcessRunner();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // 'more' blocks indefinitely if stdin remains open, and exits immediately once stdin hits EOF.
        var result = await runner.RunAsync(
            "cmd.exe",
            ["/c", "more"],
            cancellationToken: cts.Token);

        Assert.Equal(0, result.ExitCode);
        Assert.False(cts.IsCancellationRequested);
    }

    [Fact]
    public void ElevationService_BuildRestartStartInfo_SupportsOpenBackupArgument()
    {
        var info = ElevationService.BuildRestartStartInfo(@"C:\Apps\AppProof.exe", ElevationService.OpenBackupArgument);
        Assert.Equal(@"C:\Apps\AppProof.exe", info.FileName);
        Assert.Equal("runas", info.Verb);
        Assert.True(info.UseShellExecute);
        Assert.Equal("--open-backup", info.Arguments);
    }

    [Fact]
    public Task BackupViewModel_UnifiedSearch_LiveLog_AndInstallPhaseStates()
    {
        return WpfTestHost.RunAsync(async () =>
        {
            var tempDir = CreateTempDir();
            try
            {
                var observedPhases = new List<string>();
                var runner = new ControlledProcessRunner
                {
                    Handler = (args, onLine, _) =>
                    {
                        if (args[0] == "install" && args.Contains("Git.Git"))
                        {
                            onLine?.Invoke("Downloading https://example.com/git.exe");
                            onLine?.Invoke("Installer hash verified");
                            onLine?.Invoke("Starting package install...");
                            return Task.FromResult(new ProcessResult(0, "Successfully installed", string.Empty));
                        }

                        if (args[0] == "install" && args.Contains("Reboot.App"))
                        {
                            return Task.FromResult(new ProcessResult(3010, "Reboot required", string.Empty));
                        }

                        if (args[0] == "install" && args.Contains("Broken.App"))
                        {
                            return Task.FromResult(new ProcessResult(1603, string.Empty, "Fatal installer error"));
                        }

                        return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
                    }
                };

                var forwardedLogs = new List<string>();
                var historyService = new HistoryService(tempDir);
                var backupService = new BackupService(runner);
                var vm = new BackupViewModel(backupService, historyService, forwardedLogs.Add, () => true);

                var git = new BackupPackageItem { PackageIdentifier = "Git.Git", Source = "winget", Version = "2.56.0", IsSelected = true };
                var reboot = new BackupPackageItem { PackageIdentifier = "Reboot.App", Source = "winget", Version = "1.0.0", IsSelected = true };
                var broken = new BackupPackageItem { PackageIdentifier = "Broken.App", Source = "winget", Version = "2.0.0", IsSelected = true };
                git.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(BackupPackageItem.InstallPhaseText))
                    {
                        observedPhases.Add(git.InstallPhaseText);
                    }
                };

                vm.ApplyBackupData(
                    new BackupScanResult(
                        [git, reboot, broken],
                        [
                            new ManualAppEntry { Name = "Git Extensions Manual", Reason = "Niet beschikbaar in WinGet" },
                            new ManualAppEntry { Name = "OBSBOT Center", Reason = "Niet beschikbaar in WinGet" }
                        ],
                        DateTimeOffset.Now),
                    "Test");

                // Unified SearchText filters BOTH tabs simultaneously and updates FilterSummaryText
                Assert.Equal("3 WinGet • 2 handmatig", vm.FilterSummaryText);
                vm.SearchText = "Git";
                Assert.Equal(1, vm.VisibleWinGetCount);
                Assert.Equal(1, vm.VisibleManualCount);
                Assert.Equal("1 WinGet • 1 handmatig", vm.FilterSummaryText);

                vm.ClearSearchCommand.Execute(null);
                Assert.Equal(string.Empty, vm.SearchText);
                Assert.Equal(3, vm.VisibleWinGetCount);
                Assert.Equal(2, vm.VisibleManualCount);

                // Restore streams phases, sets visual states and populates local + forwarded log
                await vm.RestoreSelectedAsync();

                Assert.Contains("Downloaden...", observedPhases);
                Assert.Contains("Verifiëren...", observedPhases);
                Assert.Contains("Installeren...", observedPhases);
                Assert.Equal(BackupRowVisualState.Succeeded, git.RowVisualState);
                Assert.Equal(BackupRowVisualState.RebootRequired, reboot.RowVisualState);
                Assert.Equal(BackupRowVisualState.Failed, broken.RowVisualState);

                Assert.Contains("Downloading", vm.LogText);
                Assert.Contains("winget install", vm.LogText);
                Assert.True(forwardedLogs.Count > 0);
                Assert.True(vm.ClearLogCommand.CanExecute(null));
                vm.ClearLogCommand.Execute(null);
                Assert.Equal(string.Empty, vm.LogText);
            }
            finally
            {
                CleanupTempDir(tempDir);
            }
        });
    }

    [Fact]
    public void WpfVisualTree_BackupWindow_UniformToolbar_ActionBarMargins_Admin_Log_AndStatusStates()
    {
        WpfTestHost.Run(() =>
        {
            var tempDir = CreateTempDir();
            var bindingListener = new BindingErrorTraceListener();
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
            PresentationTraceSources.DataBindingSource.Listeners.Add(bindingListener);

            try
            {
                var runner = new ControlledProcessRunner();
                var backup = new BackupService(runner);
                var history = new HistoryService(tempDir);
                var vm = new BackupViewModel(backup, history, _ => { }, () => true);

                vm.ApplyBackupData(
                    new BackupScanResult(
                        [
                            new BackupPackageItem { PackageIdentifier = "Idle.App", Source = "winget", Version = "1.0", RowVisualState = BackupRowVisualState.Idle },
                            new BackupPackageItem { PackageIdentifier = "Installing.App", Source = "winget", Version = "1.1", RowVisualState = BackupRowVisualState.Installing, InstallPhaseText = "Downloaden..." },
                            new BackupPackageItem { PackageIdentifier = "Ok.App", Source = "winget", Version = "1.2", RowVisualState = BackupRowVisualState.Succeeded, Status = "Geïnstalleerd" },
                            new BackupPackageItem { PackageIdentifier = "Present.App", Source = "winget", Version = "1.3", RowVisualState = BackupRowVisualState.AlreadyInstalled, Status = "Al aanwezig" },
                            new BackupPackageItem { PackageIdentifier = "Reboot.App", Source = "winget", Version = "1.4", RowVisualState = BackupRowVisualState.RebootRequired, Status = "Herstart nodig" },
                            new BackupPackageItem { PackageIdentifier = "Fail.App", Source = "winget", Version = "1.5", RowVisualState = BackupRowVisualState.Failed, Status = "Mislukt (1603)", ErrorSummary = "Installer fout" }
                        ],
                        [new ManualAppEntry { Name = "OBSBOT Center", Reason = "Niet beschikbaar in WinGet" }],
                        DateTimeOffset.Now),
                    "Test");

                var window = new BackupWindow(vm, autoScanOnLoad: false)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -20000,
                    Top = -20000,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Opacity = 0
                };
                window.Show();
                try
                {
                    window.UpdateLayout();

                    // Top toolbar buttons fit cleanly
                    var scanBtn = window.FindName("ScanPcBackupButton") as Button;
                    var saveBtn = window.FindName("SaveBackupToolbarButton") as Button;
                    var loadBtn = window.FindName("LoadBackupToolbarButton") as Button;
                    Assert.NotNull(scanBtn);
                    Assert.NotNull(saveBtn);
                    Assert.NotNull(loadBtn);
                    AssertButtonTextFitsCleanly(scanBtn!);
                    AssertButtonTextFitsCleanly(saveBtn!);
                    AssertButtonTextFitsCleanly(loadBtn!);

                    // Integrated table action bar has symmetrical 10px left/right margins (matching MainWindow)
                    var actionBar = window.FindName("BackupTableActionBarBorder") as Border;
                    var selectAllBtn = window.FindName("SelectAllBackupTableButton") as Button;
                    var installBtn = window.FindName("InstallSelectedBackupButton") as Button;
                    var cancelBtn = window.FindName("CancelBackupTableButton") as Button;
                    var adminBtn = window.FindName("BackupRestartAsAdminButton") as Button;
                    var adminBadge = window.FindName("BackupAdminBadgeBorder") as Border;
                    var logExpander = window.FindName("BackupLogExpander") as Expander;
                    var logTextBox = window.FindName("LogTextBox") as TextBox;

                    Assert.NotNull(actionBar);
                    Assert.NotNull(selectAllBtn);
                    Assert.NotNull(installBtn);
                    Assert.NotNull(cancelBtn);
                    Assert.NotNull(adminBtn);
                    Assert.NotNull(adminBadge);
                    Assert.NotNull(logExpander);
                    Assert.NotNull(logTextBox);

                    AssertButtonTextFitsCleanly(selectAllBtn!);
                    AssertButtonTextFitsCleanly(installBtn!);
                    AssertButtonTextFitsCleanly(cancelBtn!);

                    var leftMargin = selectAllBtn!.TranslatePoint(new Point(0, 0), actionBar!).X;
                    var cancelRight = cancelBtn!.TranslatePoint(new Point(cancelBtn.ActualWidth, 0), actionBar!).X;
                    var rightMargin = actionBar!.ActualWidth - cancelRight;
                    Assert.InRange(leftMargin, 9.0, 11.0);
                    Assert.InRange(rightMargin, 9.0, 11.0);

                    // Expand live WinGet log and verify it renders cleanly
                    vm.AppendLog("> winget install --id Idle.App --exact");
                    logExpander!.IsExpanded = true;
                    window.UpdateLayout();
                    Assert.Contains("Idle.App", logTextBox!.Text);
                }
                finally
                {
                    window.Close();
                }

                Assert.Empty(bindingListener.Errors);
            }
            finally
            {
                PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingListener);
                CleanupTempDir(tempDir);
            }
        });
    }
    private static string GetButtonLabelText(Button button)
    {
        if (button.Content is StackPanel sp)
        {
            return sp.Children.OfType<TextBlock>().Last().Text;
        }

        return button.Content?.ToString() ?? string.Empty;
    }

    private static void AssertButtonTextFitsCleanly(Button button)
    {
        var contentPresenter = FindVisualDescendants<ContentPresenter>(button).First();
        contentPresenter.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var innerBudget = button.ActualWidth - button.Padding.Left - button.Padding.Right - 2;
        Assert.True(
            contentPresenter.DesiredSize.Width <= innerBudget,
            $"Button '{GetButtonLabelText(button)}' content width ({contentPresenter.DesiredSize.Width:F1}px) exceeds inner width ({innerBudget:F1}px)!");
    }

    private static IEnumerable<T> FindVisualDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed)
            {
                yield return typed;
            }

            foreach (var descendant in FindVisualDescendants<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static string CreateTempDir() => Path.Combine(Path.GetTempPath(), $"appproof-p8-{Guid.NewGuid():N}");

    private static void CleanupTempDir(string dir)
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
