using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using AppProof.Models;
using AppProof.Services;
using AppProof.ViewModels;
using AppProof.Views;
using Xunit;

namespace AppProof.Tests;

public partial class ThemeConsistencyTests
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
    public void ViewsAndAppXaml_ContainZeroHardcodedHexColors_AllColorsLiveInCentralTheme()
    {
        var srcAppProofDir = FindSrcAppProofDirectory();
        var themeFile = Path.Combine(srcAppProofDir, "Themes", "AppProofTheme.xaml");
        Assert.True(File.Exists(themeFile), $"Central theme file missing: {themeFile}");

        var filesToAudit = new List<string> { Path.Combine(srcAppProofDir, "App.xaml") };
        var viewsDir = Path.Combine(srcAppProofDir, "Views");
        filesToAudit.AddRange(Directory.GetFiles(viewsDir, "*.xaml"));
        filesToAudit.AddRange(Directory.GetFiles(viewsDir, "*.cs"));

        var violations = new List<string>();
        foreach (var file in filesToAudit)
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (HexColorRegex().IsMatch(lines[i]))
                {
                    violations.Add($"{Path.GetFileName(file)}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "Hardcoded hex colors found outside Themes/AppProofTheme.xaml:" + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void CentralTheme_IsMergedInAppResources_AndProvidesAllTokensAndSharedStyles()
    {
        WpfTestHost.Run(() =>
        {
            var app = Application.Current;
            Assert.NotNull(app);

            var mergedSources = app!.Resources.MergedDictionaries
                .Select(d => d.Source?.OriginalString ?? string.Empty)
                .ToList();
            Assert.Contains(mergedSources, s => s.EndsWith("Themes/AppProofTheme.xaml", StringComparison.OrdinalIgnoreCase));

            string[] requiredBrushKeys =
            [
                "AppProofGradientBrush",
                "AppProofWindowChromeBackgroundBrush",
                "AppProofWindowBackgroundBrush",
                "AppProofButtonGradientBrush",
                "AppProofButtonHoverGradientBrush",
                "AppProofButtonPressedGradientBrush",
                "AppProofSurfaceBrush",
                "AppProofSubtleSurfaceBrush",
                "AppProofBorderBrush",
                "AppProofDividerBrush",
                "AppProofColumnSeparatorBrush",
                "AppProofIconBadgeBgBrush",
                "AppProofTextPrimaryBrush",
                "AppProofTextSecondaryBrush",
                "AppProofTextMutedBrush",
                "AppProofTextOnAccentBrush",
                "AppProofPrimaryBlueBrush",
                "AppProofAccentTealBrush",
                "AppProofAccentBrightBrush",
                "AppProofAccentSoftBrush",
                "AppProofAccentBorderBrush",
                "AppProofButtonBgBrush",
                "AppProofButtonHoverBgBrush",
                "AppProofButtonPressedBgBrush",
                "AppProofHeaderTintBrush",
                "AppProofHeaderHoverBrush",
                "AppProofRowHoverBrush",
                "AppProofRowSelectedBrush",
                "AppProofSuccessBrush",
                "AppProofSuccessBgBrush",
                "AppProofInfoBrush",
                "AppProofInfoBgBrush",
                "AppProofWarningBrush",
                "AppProofWarningBgBrush",
                "AppProofDangerBrush",
                "AppProofDangerBgBrush"
            ];

            foreach (var key in requiredBrushKeys)
            {
                var resource = app.TryFindResource(key);
                Assert.True(resource is Brush, $"Expected Brush resource '{key}' in central theme.");
            }

            string[] requiredStyleKeys =
            [
                "FluentGlyphStyle",
                "FluentGlyphTealStyle",
                "FluentGlyphOnAccentStyle",
                "AppProofStatusBadgeBaseStyle",
                "AppProofSuccessBadgeStyle",
                "AppProofInfoBadgeStyle",
                "AppProofWarningBadgeStyle",
                "AppProofDangerBadgeStyle",
                "AppProofStatusBadgeGlyphStyle",
                "AppProofStatusBadgeTextStyle",
                "AppProofFilterPillStyle",
                "AppProofAdminBadgeStyle",
                "AppProofTableActionBarBorderStyle",
                "AppProofSearchTextBoxStyle",
                "FixedToolbarButtonStyle",
                "PinChoiceButtonStyle",
                "FixedAccentButtonStyle",
                "RowUpdateButtonStyle",
                "HistoryStatusTextStyle",
                "AppProofDataGridStyle",
                "AppProofProgressBarStyle",
                "AppProofInlineProgressBarStyle",
                "BottomLogExpanderStyle",
                "AppProofTabControlStyle",
                "AppProofTabItemStyle"
            ];

            foreach (var key in requiredStyleKeys)
            {
                var resource = app.TryFindResource(key);
                Assert.True(resource is Style, $"Expected Style resource '{key}' in central theme.");
            }
        });
    }

    [Fact]
    public void AllWindows_RenderCleanlyWithCentralTheme_AndZeroBindingErrors()
    {
        WpfTestHost.Run(() =>
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"appproof-theme-{Guid.NewGuid():N}");
            var bindingListener = new BindingErrorTraceListener();
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
            PresentationTraceSources.DataBindingSource.Listeners.Add(bindingListener);

            try
            {
                var runner = new DummyProcessRunner();
                var wg = new WinGetService(runner);
                var settings = new SettingsService(tempDir);
                settings.SaveSettings(new AppSettings { AutoScanOnStartup = false });
                var ts = new TaskSchedulerService(runner);
                var cleanup = new CleanupService(ts, settings);
                var history = new HistoryService(tempDir);
                var backup = new BackupService(runner);

                var mainVm = new MainViewModel(wg, settings, ts, cleanup, history, backupService: backup);
                var backupVm = new BackupViewModel(backup, history, _ => { }, () => true);
                                var scheduleVm = new ScheduleViewModel(ts, settings, cleanup, settings.LoadSettings());
                var settingsVm = new SettingsViewModel(settings, settings.LoadSettings());
                var allPinsVm = new AllPinsViewModel(wg, [], _ => { });

                Window[] windows =
                [
                    new MainWindow(mainVm),
                    new BackupWindow(backupVm, autoScanOnLoad: false),
                    new HistoryWindow(wg, history, _ => { }, () => true, () => Task.CompletedTask),
                    new ScheduleWindow(scheduleVm),
                    new SettingsWindow(settingsVm),
                    new AllPinsWindow(allPinsVm)
                ];

                foreach (var window in windows)
                {
                    window.WindowStartupLocation = WindowStartupLocation.Manual;
                    window.Left = -20000;
                    window.Top = -20000;
                    window.ShowInTaskbar = false;
                    window.ShowActivated = false;
                    window.Opacity = 0;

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

                Assert.Empty(bindingListener.Errors);
            }
            finally
            {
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

    [GeneratedRegex(@"#[0-9A-Fa-f]{6,8}")]
    private static partial Regex HexColorRegex();
}
