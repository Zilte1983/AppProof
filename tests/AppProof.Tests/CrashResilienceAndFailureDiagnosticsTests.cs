using System.IO;
using System.Text;
using System.Windows;
using AppProof.Models;
using AppProof.Services;
using AppProof.ViewModels;
using AppProof.Views;
using Xunit;

namespace AppProof.Tests;

public class CrashResilienceAndFailureDiagnosticsTests
{
    private sealed class ScriptedRunner : IProcessRunner
    {
        public Func<IReadOnlyList<string>, Action<string>?, ProcessResult> Handler { get; set; }
            = (_, _) => new ProcessResult(0, string.Empty, string.Empty);

        public Task<ProcessResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            Action<string>? onOutputLine = null,
            bool killOnCancel = true,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Handler(arguments, onOutputLine));
        }
    }

    [Fact]
    public void CleanSingleLine_StripsAnsiSequencesDutchCommaProgressAndPercentages()
    {
        Assert.Equal(string.Empty, WinGetOutputParser.CleanSingleLine("\x1b[?25l  1,42 GB / 3,50 GB"));
        Assert.Equal(string.Empty, WinGetOutputParser.CleanSingleLine("  128,5 MB / 3,50 GB (3,6%)"));
        Assert.Equal(string.Empty, WinGetOutputParser.CleanSingleLine("  47,5%"));
        Assert.Equal(string.Empty, WinGetOutputParser.CleanSingleLine("  ━━━━━━━━━━░░░░░░░░  "));
        Assert.Equal("Downloading https://example.com/uvr.exe", WinGetOutputParser.CleanSingleLine("\x1b[32mDownloading https://example.com/uvr.exe\x1b[0m"));
    }

    [Fact]
    public void ExtractErrorSummary_ExplainsKnownWinGetAndInstallerExitCodesWhenOutputIsEmpty()
    {
        LocalizationService.Instance.SetLanguage(AppLanguage.Dutch);

        var err1603 = WinGetOutputParser.ExtractErrorSummary(string.Empty, string.Empty, 1603);
        Assert.NotNull(err1603);
        Assert.Contains("1603", err1603);

        var hashErr = WinGetOutputParser.ExtractErrorSummary(string.Empty, string.Empty, -1978335215);
        Assert.NotNull(hashErr);
        Assert.Contains("SHA-256", hashErr);

        var downloadErr = WinGetOutputParser.ExtractErrorSummary(string.Empty, string.Empty, -1978335226);
        Assert.NotNull(downloadErr);
        Assert.Contains("Downloaden", downloadErr);
    }

    [Fact]
    public void ProcessRunner_AppendCappedLine_CapsMemoryUsage()
    {
        var sb = new StringBuilder();
        var sync = new object();
        var chunk = new string('X', 100_000);

        for (var i = 0; i < 30; i++)
        {
            ProcessRunner.AppendCappedLine(sb, sync, chunk);
        }

        Assert.True(sb.Length <= ProcessRunner.MaxCapturedOutputChars);
    }

    [Fact]
    public async Task ProcessRunner_SurvivesThrowingOutputCallback_AndReturnsCleanly()
    {
        var runner = new ProcessRunner();
        var result = await runner.RunAsync(
            "cmd.exe",
            ["/c", "echo hello-from-cmd"],
            onOutputLine: _ => throw new InvalidOperationException("Simulated UI callback failure"));

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("hello-from-cmd", result.StandardOutput);
    }

    [Fact]
    public void DiagnosticLogService_WritesOperationLogAndCrashLog()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"appproof-diag-{Guid.NewGuid():N}");
        try
        {
            var service = new DiagnosticLogService(tempDir);

            string? opLogPath;
            using (var session = service.StartOperationLog("update", "Anjok07.UltimateVocalRemover", "Ultimate Vocal Remover", "5.5.0", "5.6.0"))
            {
                opLogPath = session.FilePath;
                session.WriteLine("Downloading installer...");
                session.WriteLine("Installer failed with exit code: 1603");
                session.WriteFooter(succeeded: false, exitCode: 1603, errorSummary: "Installer failed with exit code: 1603");
            }

            Assert.NotNull(opLogPath);
            Assert.True(File.Exists(opLogPath));
            var opContent = File.ReadAllText(opLogPath!);
            Assert.Contains("Ultimate Vocal Remover", opContent);
            Assert.Contains("Anjok07.UltimateVocalRemover", opContent);
            Assert.Contains("ExitCode: 1603", opContent);

            var crashPath = service.WriteCrashLog("UnitTest", new InvalidOperationException("Boom"));
            Assert.NotNull(crashPath);
            Assert.True(File.Exists(crashPath));
            Assert.True(File.Exists(service.LastCrashLogPath));
            Assert.Contains("Boom", File.ReadAllText(crashPath!));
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
    public async Task AsyncRelayCommand_RoutesUnhandledExecuteExceptionsToHandler()
    {
        var previous = AsyncRelayCommand.UnhandledExceptionHandler;
        try
        {
            var tcs = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
            AsyncRelayCommand.UnhandledExceptionHandler = ex => tcs.TrySetResult(ex);

            var cmd = new AsyncRelayCommand(async () =>
            {
                await Task.Yield();
                throw new InvalidOperationException("Command crash");
            });

            cmd.Execute(null);
            var captured = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsType<InvalidOperationException>(captured);
            Assert.Equal("Command crash", captured.Message);
        }
        finally
        {
            AsyncRelayCommand.UnhandledExceptionHandler = previous;
        }
    }

    [Fact]
    public void FailedUpdate_PersistsLogFile_ShowsFailureBannerInMainAndHistory_AndCoalescesBackgroundLogs()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"appproof-fail-ux-{Guid.NewGuid():N}");
        try
        {
            WpfTestHost.Run(() =>
            {
                LocalizationService.Instance.SetLanguage(AppLanguage.Dutch);

                var runner = new ScriptedRunner
                {
                    Handler = (args, onLine) =>
                    {
                        if (args[0] == "upgrade" && !args.Contains("--id"))
                        {
                            return new ProcessResult(0,
                                "Name                    Id                            Version  Available  Source\n" +
                                "--------------------------------------------------------------------------------\n" +
                                "Ultimate Vocal Remover  Anjok07.UltimateVocalRemover  5.5.0    5.6.0      winget\n",
                                string.Empty);
                        }

                        if (args[0] == "pin")
                        {
                            return new ProcessResult(0, "There are no pins configured.", string.Empty);
                        }

                        if (args[0] == "upgrade" && args.Contains("--id"))
                        {
                            onLine?.Invoke("Downloading https://example.com/UVR_v5.6.0_setup.exe");
                            onLine?.Invoke("Installer hash does not match; this cannot be overridden when running as admin");
                            return new ProcessResult(
                                -1978335215,
                                "Installer hash does not match; this cannot be overridden when running as admin",
                                string.Empty);
                        }

                        return new ProcessResult(0, string.Empty, string.Empty);
                    }
                };

                var winGet = new WinGetService(runner);
                var settings = new SettingsService(tempDir);
                var taskScheduler = new TaskSchedulerService(runner);
                var cleanup = new CleanupService(taskScheduler, settings);
                var history = new HistoryService(tempDir);
                var diag = new DiagnosticLogService(tempDir);
                var vm = new MainViewModel(winGet, settings, taskScheduler, cleanup, history, diagnosticLogService: diag);

                vm.ScanAsync().GetAwaiter().GetResult();
                var uvr = Assert.Single(vm.Updates);
                uvr.IsSelected = true;

                vm.UpdateSelectedCommand.ExecuteAsync(null).GetAwaiter().GetResult();

                Assert.Equal(PackageRowVisualState.Failed, uvr.RowVisualState);
                Assert.Equal(-1978335215, uvr.LastExitCode);
                Assert.True(uvr.HasLogFile);
                Assert.False(string.IsNullOrWhiteSpace(uvr.LastLogFilePath));
                Assert.Contains("Installer hash does not match", File.ReadAllText(uvr.LastLogFilePath!));

                // InspectFailure selects the row and expands the Live WinGet Log.
                vm.InspectFailureCommand.Execute(uvr);
                Assert.Same(uvr, vm.SelectedPackage);
                Assert.True(vm.IsLogExpanded);
                Assert.True(vm.HasSelectedFailure);
                Assert.True(vm.SelectedHasFailureLogFile);
                Assert.Contains("Installer hash does not match", vm.SelectedFailureDetailText);

                // Verify MainWindow renders the failure banner cleanly when selected.
                var mainWindow = new MainWindow(vm);
                mainWindow.Measure(new Size(1360, 780));
                mainWindow.Arrange(new Rect(0, 0, 1360, 780));
                mainWindow.UpdateLayout();

                var mainFailureBanner = mainWindow.FindName("SelectedFailureBanner") as FrameworkElement;
                Assert.NotNull(mainFailureBanner);
                Assert.Equal(Visibility.Visible, mainFailureBanner!.Visibility);

                // Verify History recorded the LogFilePath and HistoryWindow shows the failure strip.
                var historyVm = new HistoryViewModel(winGet, history, _ => { });
                var entry = Assert.Single(historyVm.Entries);
                Assert.False(entry.Success);
                Assert.True(entry.HasLogFile);
                Assert.Equal(uvr.LastLogFilePath, entry.LogFilePath);

                historyVm.SelectedEntry = entry;
                Assert.True(historyVm.HasSelectedFailure);
                Assert.True(historyVm.HasSelectedLogFile);
                Assert.True(historyVm.OpenSelectedLogFileCommand.CanExecute(null));

                var historyWindow = new HistoryWindow(winGet, history, _ => { }, () => true, () => Task.CompletedTask);
                historyWindow.DataContext = historyVm;
                historyWindow.Measure(new Size(980, 560));
                historyWindow.Arrange(new Rect(0, 0, 980, 560));
                historyWindow.UpdateLayout();

                var historyFailureBanner = historyWindow.FindName("HistoryFailureBanner") as FrameworkElement;
                Assert.NotNull(historyFailureBanner);
                Assert.Equal(Visibility.Visible, historyFailureBanner!.Visibility);

                // Background AppendLog flood does not throw and FlushPendingLog makes latest lines visible.
                var tasks = Enumerable.Range(0, 200)
                    .Select(i => Task.Run(() => vm.AppendLog($"Background burst line {i}")))
                    .ToArray();
                Task.WaitAll(tasks);
                vm.FlushPendingLog();
                Assert.Contains("Background burst line", vm.LogText);

                vm.CancelBackgroundTasks();
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
