using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AppProof.Helpers;
using AppProof.Models;
using AppProof.Services;
using AppProof.ViewModels;
using AppProof.Views;
using Xunit;

namespace AppProof.Tests;

public partial class Phase8ThemeTests
{
    private sealed class DummyProcessRunner : IProcessRunner
    {
        public Task<ProcessResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            Action<string>? onOutputLine = null,
            bool killOnCancel = true,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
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
    public void AllThemePalettes_HaveExactKeyParity_AndViewsUseDynamicResourceForAllThemeBrushes()
    {
        WpfTestHost.Run(() =>
        {
            var palettes = Enum.GetValues<AppTheme>()
                .ToDictionary(
                    theme => theme,
                    theme => new ResourceDictionary { Source = ThemeService.GetPaletteUri(theme) });

            var baselineKeys = palettes[AppTheme.OceanDark].Keys.Cast<string>().OrderBy(k => k).ToList();
            Assert.NotEmpty(baselineKeys);
            Assert.Contains("AppProofWindowChromeBackgroundBrush", baselineKeys);
            Assert.Contains("AppProofWindowBackgroundBrush", baselineKeys);
            Assert.Contains("AppProofSurfaceBrush", baselineKeys);
            Assert.Contains("AppProofBorderBrush", baselineKeys);

            foreach (var (theme, dict) in palettes)
            {
                var keys = dict.Keys.Cast<string>().OrderBy(k => k).ToList();
                Assert.Equal(baselineKeys, keys);

                foreach (var key in keys)
                {
                    Assert.True(dict[key] is Brush, $"Palette {theme} key '{key}' must be a Brush.");
                }
            }
        });

        // Verify zero StaticResource brush bindings remain in central styles or views (must be DynamicResource for live switch).
        var srcAppProofDir = FindSrcAppProofDirectory();
        var xamlFiles = new List<string>
        {
            Path.Combine(srcAppProofDir, "Themes", "AppProofTheme.xaml")
        };
        xamlFiles.AddRange(Directory.GetFiles(Path.Combine(srcAppProofDir, "Views"), "*.xaml"));

        var staticBrushViolations = new List<string>();
        foreach (var file in xamlFiles)
        {
            var content = File.ReadAllText(file);
            foreach (Match match in StaticThemeBrushRegex().Matches(content))
            {
                staticBrushViolations.Add($"{Path.GetFileName(file)}: {match.Value}");
            }
        }

        Assert.True(
            staticBrushViolations.Count == 0,
            "Theme brushes must use DynamicResource so live switching updates all controls:" + Environment.NewLine
            + string.Join(Environment.NewLine, staticBrushViolations));
    }

    [Fact]
    public void ThemeSettingsPersistence_AndBackdropFallbackColors_WorkAsExpected()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"appproof-theme-persist-{Guid.NewGuid():N}");
        try
        {
            var settingsService = new SettingsService(tempDir);

            // Legacy settings file without Theme defaults cleanly to OceanDark.
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(Path.Combine(tempDir, "settings.json"), """{"HideBetaVersions":true}""");
            Assert.Equal(AppTheme.OceanDark, settingsService.LoadSettings().Theme);

            foreach (var theme in Enum.GetValues<AppTheme>())
            {
                var settings = settingsService.LoadSettings();
                settings.Theme = theme;
                settingsService.SaveSettings(settings);
                Assert.Equal(theme, settingsService.LoadSettings().Theme);
            }

            Assert.False(ThemeService.IsLightTheme(AppTheme.OceanDark));
            Assert.False(ThemeService.IsLightTheme(AppTheme.OceanGlass));
            Assert.False(ThemeService.IsLightTheme(AppTheme.MidnightObsidian));
            Assert.True(ThemeService.IsLightTheme(AppTheme.CrystalLight));

            Assert.True(ThemeService.UsesGlassBackdrop(AppTheme.OceanGlass));
            Assert.False(ThemeService.UsesGlassBackdrop(AppTheme.OceanDark));
            Assert.False(ThemeService.UsesGlassBackdrop(AppTheme.MidnightObsidian));
            Assert.False(ThemeService.UsesGlassBackdrop(AppTheme.CrystalLight));

            // Win11 Acrylic uses transparent composition target; Win10 falls back to rich dark ocean navy.
            Assert.Equal(Colors.Transparent, WindowBackdropHelper.GetCompositionBackgroundColor(AppTheme.OceanGlass, acrylicSupported: true));
            var win10Fallback = WindowBackdropHelper.GetCompositionBackgroundColor(AppTheme.OceanGlass, acrylicSupported: false);
            Assert.Equal(255, win10Fallback.A);
            Assert.NotEqual(Colors.Black, win10Fallback);

            Assert.Equal(Color.FromRgb(0x11, 0x13, 0x18), WindowBackdropHelper.GetCompositionBackgroundColor(AppTheme.MidnightObsidian, acrylicSupported: true));
            Assert.Equal(Color.FromRgb(0xEE, 0xF4, 0xFA), WindowBackdropHelper.GetCompositionBackgroundColor(AppTheme.CrystalLight, acrylicSupported: true));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void WpfVisualTree_LiveThemeSwitch_UpdatesMainWindowAndSettingsWindow_WithZeroBindingErrors()
    {
        WpfTestHost.Run(() =>
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"appproof-live-theme-{Guid.NewGuid():N}");
            var bindingListener = new BindingErrorTraceListener();
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
            PresentationTraceSources.DataBindingSource.Listeners.Add(bindingListener);

            try
            {
                ThemeService.Instance.SetTheme(AppTheme.OceanDark);

                var runner = new DummyProcessRunner();
                var wg = new WinGetService(runner);
                var settingsService = new SettingsService(tempDir);
                var appSettings = new AppSettings { AutoScanOnStartup = false, Theme = AppTheme.OceanDark };
                settingsService.SaveSettings(appSettings);
                var ts = new TaskSchedulerService(runner);
                var cleanup = new CleanupService(ts, settingsService);
                var history = new HistoryService(tempDir);
                var backup = new BackupService(runner);

                var mainVm = new MainViewModel(wg, settingsService, ts, cleanup, history, backupService: backup);
                var settingsVm = new SettingsViewModel(settingsService, appSettings);

                var mainWindow = Phase8SelfUpdateTests.CreateOffscreenWindow(new MainWindow(mainVm));
                var settingsWindow = Phase8SelfUpdateTests.CreateOffscreenWindow(new SettingsWindow(settingsVm));

                mainWindow.Show();
                settingsWindow.Show();
                try
                {
                    mainWindow.UpdateLayout();
                    settingsWindow.UpdateLayout();

                    var themeCombo = settingsWindow.FindName("ThemeComboBox") as ComboBox;
                    var langSection = settingsWindow.FindName("LanguageSectionBorder") as Border;
                    Assert.NotNull(themeCombo);
                    Assert.NotNull(langSection);
                    Assert.Equal(4, settingsVm.ThemeOptions.Count);

                    // 1. Switch live to Ocean Glass (Frosted)
                    themeCombo!.SelectedValue = AppTheme.OceanGlass;
                    mainWindow.UpdateLayout();
                    settingsWindow.UpdateLayout();

                    Assert.Equal(AppTheme.OceanGlass, ThemeService.Instance.CurrentTheme);
                    Assert.Equal(AppTheme.OceanGlass, settingsService.LoadSettings().Theme);
                    Assert.Equal(Colors.Transparent, ((SolidColorBrush)mainWindow.Background).Color);
                    var glassSurface = Assert.IsType<LinearGradientBrush>(langSection!.Background);
                    Assert.All(glassSurface.GradientStops, stop =>
                        Assert.True(stop.Color.A < 220, $"Expected translucent glass surface stop, got alpha {stop.Color.A}"));
                    Assert.IsType<LinearGradientBrush>(langSection.BorderBrush);

                    // 2. Switch live to Midnight Obsidian
                    themeCombo.SelectedValue = AppTheme.MidnightObsidian;
                    mainWindow.UpdateLayout();
                    settingsWindow.UpdateLayout();

                    Assert.Equal(AppTheme.MidnightObsidian, ThemeService.Instance.CurrentTheme);
                    Assert.Equal(Color.FromRgb(0x11, 0x13, 0x18), ((SolidColorBrush)mainWindow.Background).Color);
                    Assert.Equal(Color.FromRgb(0x1B, 0x1F, 0x27), ((SolidColorBrush)langSection.Background).Color);

                    // 3. Switch live to Crystal Light (also verifies WPF ThemeMode.Light switch)
                    themeCombo.SelectedValue = AppTheme.CrystalLight;
                    mainWindow.UpdateLayout();
                    settingsWindow.UpdateLayout();

                    Assert.Equal(AppTheme.CrystalLight, ThemeService.Instance.CurrentTheme);
#pragma warning disable WPF0001
                    Assert.Equal(ThemeMode.Light, Application.Current!.ThemeMode);
#pragma warning restore WPF0001
                    Assert.Equal(Color.FromRgb(0xEE, 0xF4, 0xFA), ((SolidColorBrush)mainWindow.Background).Color);
                    Assert.Equal(Colors.White, ((SolidColorBrush)langSection.Background).Color);
                    Assert.Equal(Color.FromRgb(0x10, 0x23, 0x3A), ((SolidColorBrush)mainWindow.Foreground).Color);

                    // 4. Switch live back to Ocean Dark
                    themeCombo.SelectedValue = AppTheme.OceanDark;
                    mainWindow.UpdateLayout();
                    settingsWindow.UpdateLayout();

                    Assert.Equal(AppTheme.OceanDark, ThemeService.Instance.CurrentTheme);
#pragma warning disable WPF0001
                    Assert.Equal(ThemeMode.Dark, Application.Current!.ThemeMode);
#pragma warning restore WPF0001
                    Assert.Equal(Color.FromRgb(0x10, 0x25, 0x40), ((SolidColorBrush)mainWindow.Background).Color);
                    Assert.Equal(Color.FromRgb(0x18, 0x34, 0x54), ((SolidColorBrush)langSection.Background).Color);
                }
                finally
                {
                    settingsWindow.Close();
                    mainWindow.Close();
                }

                Assert.Empty(bindingListener.Errors);
            }
            finally
            {
                ThemeService.Instance.SetTheme(AppTheme.OceanDark);
                PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingListener);
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        });
    }

    [Fact]
    public void WpfVisualTree_AllSixWindows_RenderCleanlyAcrossAllFourThemes()
    {
        WpfTestHost.Run(() =>
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"appproof-all-themes-{Guid.NewGuid():N}");
            var bindingListener = new BindingErrorTraceListener();
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
            PresentationTraceSources.DataBindingSource.Listeners.Add(bindingListener);

            try
            {
                var runner = new DummyProcessRunner();
                var wg = new WinGetService(runner);
                var settingsService = new SettingsService(tempDir);
                var ts = new TaskSchedulerService(runner);
                var cleanup = new CleanupService(ts, settingsService);
                var history = new HistoryService(tempDir);
                var backup = new BackupService(runner);

                foreach (var theme in Enum.GetValues<AppTheme>())
                {
                    ThemeService.Instance.SetTheme(theme);
                    var appSettings = new AppSettings { AutoScanOnStartup = false, Theme = theme };
                    settingsService.SaveSettings(appSettings);

                    var mainVm = new MainViewModel(wg, settingsService, ts, cleanup, history, backupService: backup);
                    var backupVm = new BackupViewModel(backup, history, _ => { }, () => true);
                    var scheduleVm = new ScheduleViewModel(ts, settingsService, cleanup, appSettings);
                    var settingsVm = new SettingsViewModel(settingsService, appSettings);
                    var allPinsVm = new AllPinsViewModel(wg, [], _ => { });

                    Window[] windows =
                    [
                        Phase8SelfUpdateTests.CreateOffscreenWindow(new MainWindow(mainVm)),
                        Phase8SelfUpdateTests.CreateOffscreenWindow(new BackupWindow(backupVm, autoScanOnLoad: false)),
                        Phase8SelfUpdateTests.CreateOffscreenWindow(new HistoryWindow(wg, history, _ => { }, () => true, () => Task.CompletedTask)),
                        Phase8SelfUpdateTests.CreateOffscreenWindow(new ScheduleWindow(scheduleVm, autoLoadOnLoaded: false)),
                        Phase8SelfUpdateTests.CreateOffscreenWindow(new SettingsWindow(settingsVm)),
                        Phase8SelfUpdateTests.CreateOffscreenWindow(new AllPinsWindow(allPinsVm))
                    ];

                    foreach (var window in windows)
                    {
                        window.Show();
                        try
                        {
                            window.UpdateLayout();
                        }
                        finally
                        {
                            window.Close();
                        }
                    }
                }

                Assert.Empty(bindingListener.Errors);
            }
            finally
            {
                ThemeService.Instance.SetTheme(AppTheme.OceanDark);
                PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingListener);
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        });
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

    [GeneratedRegex(@"\{StaticResource\s+AppProof\w*Brush\}")]
    private static partial Regex StaticThemeBrushRegex();
}
