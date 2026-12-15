using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AppProof.Helpers;
using System.Windows.Threading;
using AppProof.Models;
using AppProof.Services;
using AppProof.ViewModels;
using AppProof.Views;
using Xunit;

namespace AppProof.Tests;

internal static class WpfTestHost
{
    private static readonly object InitLock = new();
    private static Dispatcher? _dispatcher;

    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void InitializeResourceAssembly()
    {
        try
        {
            Application.ResourceAssembly = typeof(App).Assembly;
        }
        catch (InvalidOperationException)
        {
            // Already set.
        }

        LocalizationService.Instance.SetLanguage(AppLanguage.Dutch);
    }

    public static void Run(Action action)
    {
        EnsureStarted();
        Exception? captured = null;
        _dispatcher!.Invoke(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });

        if (captured is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    public static Task RunAsync(Func<Task> action)
    {
        EnsureStarted();
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _dispatcher!.BeginInvoke(new Func<Task>(async () =>
        {
            try
            {
                await action();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        }));
        return tcs.Task;
    }

    private static void EnsureStarted()
    {
        if (_dispatcher is not null)
        {
            return;
        }

        lock (InitLock)
        {
            if (_dispatcher is not null)
            {
                return;
            }

            using var ready = new ManualResetEventSlim(false);
            var thread = new Thread(() =>
            {
                if (Application.Current is null)
                {
                    App.SuppressStartupForTests = true;
                    var app = new App
                    {
                        ShutdownMode = ShutdownMode.OnExplicitShutdown
                    };
                    app.InitializeComponent();
                }

                _dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            })
            {
                IsBackground = true
            };

            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();
        }
    }
}

public class Phase7UxWorkflowTests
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

    [Theory]
    [InlineData("2.106.1", "2.*", true)]
    [InlineData("2.0.0", "2.*", true)]
    [InlineData("2", "2.*", true)]
    [InlineData("v2.106.1", "2.*", true)]
    [InlineData("3.0.0", "2.*", false)]
    [InlineData("20.1.0", "2.*", false)]
    [InlineData("1.4.9", "1.4.*", true)]
    [InlineData("1.5.0", "1.4.*", false)]
    [InlineData("2.106.1", "2.106.1", true)]
    [InlineData("2.106.2", "2.106.1", false)]
    [InlineData("2.106.1", "", false)]
    public void IsVersionAllowedByGate_EvaluatesMasksAccurately(string available, string mask, bool expected)
    {
        Assert.Equal(expected, PackageUpdateItem.IsVersionAllowedByGate(available, mask));
    }

    [Fact]
    public void GatingPin_AllowsUpdateWithinMajorVersionMask_AndBlocksMajorJumpOutsideMask()
    {
        WpfTestHost.Run(() =>
        {
            var tempDir = CreateTempDir();
            try
            {
                var runner = new ControlledProcessRunner
                {
                    Handler = (args, _, _) =>
                    {
                        if (args[0] == "upgrade" && args.Contains("--include-pinned"))
                        {
                            return Task.FromResult(new ProcessResult(0,
                                "Name        Id               Version   Available  Source\n" +
                                "--------------------------------------------------------\n" +
                                "GitHub CLI  GitHub.cli       2.106.0   2.106.1    winget\n" +
                                "Node.js     OpenJS.NodeJS    20.11.0   22.0.0     winget\n",
                                ""));
                        }

                        if (args[0] == "pin" && args[1] == "list")
                        {
                            return Task.FromResult(new ProcessResult(0,
                                "Name       Id            Version Source Pin type Pinned version\n" +
                                "---------------------------------------------------------------\n" +
                                "GitHub CLI GitHub.cli    2.106.0 winget Gating   2.*\n" +
                                "Node.js    OpenJS.NodeJS 20.11.0 winget Gating   20.*\n",
                                ""));
                        }

                        if (args[0] == "upgrade" && args.Contains("--id"))
                        {
                            return Task.FromResult(new ProcessResult(0, "Successfully installed", ""));
                        }

                        return Task.FromResult(new ProcessResult(0, "", ""));
                    }
                };

                var vm = CreateViewModel(tempDir, runner);
                vm.ScanAsync().GetAwaiter().GetResult();

                var gh = vm.Updates.Single(u => u.Id == "GitHub.cli");
                var node = vm.Updates.Single(u => u.Id == "OpenJS.NodeJS");

                // GitHub CLI: 2.106.1 fits inside Gating 2.* -> MUST be selectable and updatable!
                Assert.True(gh.IsPinned);
                Assert.Equal(PinType.Gating, gh.PinType);
                Assert.Equal("2.*", gh.PinnedVersion);
                Assert.False(gh.IsUpdateBlockedByPin);
                Assert.True(gh.CanSelectForUpdate);
                Assert.Equal(PackageRowVisualState.Idle, gh.RowVisualState);
                Assert.Equal("Beschikbaar", gh.Status);

                gh.IsSelected = true;
                Assert.True(gh.IsSelected);
                Assert.Equal(1, vm.SelectedCount);
                Assert.True(vm.IsSingleSelectionMode);
                Assert.True(vm.UpdateSinglePackageCommand.CanExecute(gh));

                // Node.js: 22.0.0 is outside Gating 20.* -> MUST stay blocked!
                Assert.True(node.IsPinned);
                Assert.Equal(PinType.Gating, node.PinType);
                Assert.Equal("20.*", node.PinnedVersion);
                Assert.True(node.IsUpdateBlockedByPin);
                Assert.False(node.CanSelectForUpdate);
                Assert.Equal(PackageRowVisualState.Pinned, node.RowVisualState);
                Assert.Contains("Vastgepind", node.Status);

                node.IsSelected = true;
                Assert.False(node.IsSelected);
                Assert.False(vm.UpdateSinglePackageCommand.CanExecute(node));

                // Execute 1-click update on GitHub CLI (allowed by 2.*)
                vm.UpdateSinglePackageCommand.ExecuteAsync(gh).GetAwaiter().GetResult();
                Assert.Equal(PackageRowVisualState.Succeeded, gh.RowVisualState);
                Assert.True(gh.IsUpdated);
                Assert.Equal("2.106.1", gh.CurrentVersion);
            }
            finally
            {
                CleanupTempDir(tempDir);
            }
        });
    }

    [Fact]
    public void UpdateSinglePackageCommand_StreamsPhases_AndRecordsHistory()
    {
        WpfTestHost.Run(() =>
        {
            var tempDir = CreateTempDir();
            try
            {
                var observedStates = new List<PackageRowVisualState>();
                var observedPhases = new List<string>();
                var restartCanExecuteDuringUpdate = true;

                var runner = new ControlledProcessRunner();
                MainViewModel? vmRef = null;
                PackageUpdateItem? targetRef = null;

                runner.Handler = (args, onOutput, _) =>
                {
                    if (args[0] == "upgrade" && args.Contains("--include-pinned"))
                    {
                        return Task.FromResult(new ProcessResult(0,
                            "Name    Id          Version  Available  Source\n" +
                            "----------------------------------------------\n" +
                            "Git     Git.Git     2.55.0   2.56.0     winget\n" +
                            "7-Zip   7zip.7zip   24.08    24.09      winget\n",
                            ""));
                    }

                    if (args[0] == "pin" && args[1] == "list")
                    {
                        return Task.FromResult(new ProcessResult(0, "There are no pins configured.", ""));
                    }

                    if (args[0] == "upgrade" && args.Contains("--id"))
                    {
                        restartCanExecuteDuringUpdate = vmRef!.RestartAsAdminCommand.CanExecute(null);
                        observedStates.Add(targetRef!.RowVisualState);

                        onOutput?.Invoke("Downloading https://example.org/git.exe");
                        observedPhases.Add(targetRef.UpdatePhaseText);

                        onOutput?.Invoke("Successfully verified installer hash");
                        observedPhases.Add(targetRef.UpdatePhaseText);

                        onOutput?.Invoke("Starting package install...");
                        observedPhases.Add(targetRef.UpdatePhaseText);

                        return Task.FromResult(new ProcessResult(0, "Successfully installed", ""));
                    }

                    return Task.FromResult(new ProcessResult(0, "", ""));
                };

                var vm = CreateViewModel(tempDir, runner);
                vmRef = vm;

                vm.ScanAsync().GetAwaiter().GetResult();
                var git = vm.Updates.Single(u => u.Id == "Git.Git");
                var sevenZip = vm.Updates.Single(u => u.Id == "7zip.7zip");
                targetRef = git;

                Assert.False(git.IsSelected);
                Assert.False(vm.IsSingleSelectionMode);
                Assert.Equal("Update selectie (0)", vm.UpdateButtonText);

                git.IsSelected = true;
                Assert.True(vm.IsSingleSelectionMode);
                Assert.Equal("Update selectie (1)", vm.UpdateButtonText);
                Assert.True(vm.UpdateSinglePackageCommand.CanExecute(git));

                vm.UpdateSinglePackageCommand.ExecuteAsync(git).GetAwaiter().GetResult();

                Assert.False(restartCanExecuteDuringUpdate);
                Assert.Contains(PackageRowVisualState.Updating, observedStates);
                Assert.Equal(["Downloaden...", "Verifiëren...", "Installeren..."], observedPhases);

                Assert.Equal(PackageRowVisualState.Succeeded, git.RowVisualState);
                Assert.True(git.IsUpdated);
                Assert.Equal("2.56.0", git.CurrentVersion);
                Assert.Equal("Bijgewerkt", git.Status);
                Assert.False(vm.UpdateSinglePackageCommand.CanExecute(git));
                Assert.True(vm.IsStatusHighlighted);
                Assert.False(vm.IsSingleSelectionMode);

                Assert.Equal(PackageRowVisualState.Idle, sevenZip.RowVisualState);
                Assert.True(vm.UpdateSinglePackageCommand.CanExecute(sevenZip));

                var history = vm.HistoryService.LoadHistory();
                var entry = Assert.Single(history);
                Assert.Equal(HistoryEntry.ActionUpdate, entry.Action);
                Assert.Equal("Git.Git", entry.PackageId);
                Assert.Equal("2.55.0", entry.FromVersion);
                Assert.Equal("2.56.0", entry.ToVersion);
                Assert.True(entry.Success);
            }
            finally
            {
                CleanupTempDir(tempDir);
            }
        });
    }

    [Fact]
    public void UpdateSinglePackage_HandlesRebootRequiredAndFailedVisualStates()
    {
        WpfTestHost.Run(() =>
        {
            var tempDir = CreateTempDir();
            try
            {
                var runner = new ControlledProcessRunner
                {
                    Handler = (args, _, _) =>
                    {
                        if (args[0] == "upgrade" && args.Contains("--include-pinned"))
                        {
                            return Task.FromResult(new ProcessResult(0,
                                "Name    Id          Version  Available  Source\n" +
                                "----------------------------------------------\n" +
                                "Git     Git.Git     2.55.0   2.56.0     winget\n" +
                                "7-Zip   7zip.7zip   24.08    24.09      winget\n",
                                ""));
                        }

                        if (args[0] == "pin")
                        {
                            return Task.FromResult(new ProcessResult(0, "There are no pins configured.", ""));
                        }

                        if (args[0] == "upgrade" && args.Contains("Git.Git"))
                        {
                            return Task.FromResult(new ProcessResult(3010, "Reboot required", ""));
                        }

                        if (args[0] == "upgrade" && args.Contains("7zip.7zip"))
                        {
                            return Task.FromResult(new ProcessResult(1603, "", "Installer failed with fatal error"));
                        }

                        return Task.FromResult(new ProcessResult(0, "", ""));
                    }
                };

                var vm = CreateViewModel(tempDir, runner);
                vm.ScanAsync().GetAwaiter().GetResult();

                var git = vm.Updates.Single(u => u.Id == "Git.Git");
                var sevenZip = vm.Updates.Single(u => u.Id == "7zip.7zip");

                vm.UpdateSinglePackageCommand.ExecuteAsync(git).GetAwaiter().GetResult();
                Assert.Equal(PackageRowVisualState.RebootRequired, git.RowVisualState);
                Assert.True(git.IsUpdated);
                Assert.Contains("herstart", git.StatusCellTooltip, StringComparison.OrdinalIgnoreCase);

                vm.UpdateSinglePackageCommand.ExecuteAsync(sevenZip).GetAwaiter().GetResult();
                Assert.Equal(PackageRowVisualState.Failed, sevenZip.RowVisualState);
                Assert.False(sevenZip.IsUpdated);
                Assert.True(sevenZip.CanSelectForUpdate);
                Assert.False(string.IsNullOrWhiteSpace(sevenZip.ErrorSummary));
                Assert.Contains("Installer failed", sevenZip.StatusCellTooltip, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                CleanupTempDir(tempDir);
            }
        });
    }

    [Fact]
    public void BatchUpdate_QueuesAllSelectedItems_SwitchesRowByRow_AndSupportsCancellation()
    {
        WpfTestHost.Run(() =>
        {
            var tempDir = CreateTempDir();
            try
            {
                var snapshotsDuringRun = new List<(string RunningId, PackageRowVisualState App1State, PackageRowVisualState App2State, bool IsIndeterminate, double Max)>();
                MainViewModel? vmRef = null;
                PackageUpdateItem? app1Ref = null;
                PackageUpdateItem? app2Ref = null;
                var cancelDuringFirst = false;

                var runner = new ControlledProcessRunner
                {
                    Handler = (args, _, _) =>
                    {
                        if (args[0] == "upgrade" && args.Contains("--include-pinned"))
                        {
                            return Task.FromResult(new ProcessResult(0,
                                "Name    Id          Version  Available  Source\n" +
                                "----------------------------------------------\n" +
                                "Git     Git.Git     2.55.0   2.56.0     winget\n" +
                                "7-Zip   7zip.7zip   24.08    24.09      winget\n",
                                ""));
                        }

                        if (args[0] == "pin")
                        {
                            return Task.FromResult(new ProcessResult(0, "There are no pins configured.", ""));
                        }

                        if (args[0] == "upgrade" && args.Contains("--id"))
                        {
                            var id = args[args.ToList().IndexOf("--id") + 1];
                            snapshotsDuringRun.Add((id, app1Ref!.RowVisualState, app2Ref!.RowVisualState, vmRef!.IsProgressIndeterminate, vmRef.ProgressMaximum));

                            if (cancelDuringFirst && id == "Git.Git")
                            {
                                vmRef.CancelUpdateCommand.Execute(null);
                            }

                            return Task.FromResult(new ProcessResult(0, "Successfully installed", ""));
                        }

                        return Task.FromResult(new ProcessResult(0, "", ""));
                    }
                };

                var vm = CreateViewModel(tempDir, runner);
                vmRef = vm;
                vm.ScanAsync().GetAwaiter().GetResult();

                var git = vm.Updates.Single(u => u.Id == "Git.Git");
                var sevenZip = vm.Updates.Single(u => u.Id == "7zip.7zip");
                app1Ref = git;
                app2Ref = sevenZip;

                git.IsSelected = true;
                Assert.True(vm.IsSingleSelectionMode);
                sevenZip.IsSelected = true;
                Assert.False(vm.IsSingleSelectionMode);
                Assert.Equal("Update selectie (2)", vm.UpdateButtonText);

                vm.UpdateSelectedCommand.ExecuteAsync(null).GetAwaiter().GetResult();

                Assert.Equal(2, snapshotsDuringRun.Count);
                Assert.Equal(("Git.Git", PackageRowVisualState.Updating, PackageRowVisualState.Queued, false, 2d), snapshotsDuringRun[0]);
                Assert.Equal(("7zip.7zip", PackageRowVisualState.Succeeded, PackageRowVisualState.Updating, false, 2d), snapshotsDuringRun[1]);

                Assert.Equal(PackageRowVisualState.Succeeded, git.RowVisualState);
                Assert.Equal(PackageRowVisualState.Succeeded, sevenZip.RowVisualState);
                Assert.Equal("Update selectie (0)", vm.UpdateButtonText);

                snapshotsDuringRun.Clear();
                cancelDuringFirst = true;
                vm.ScanAsync().GetAwaiter().GetResult();
                git = vm.Updates.Single(u => u.Id == "Git.Git");
                sevenZip = vm.Updates.Single(u => u.Id == "7zip.7zip");
                app1Ref = git;
                app2Ref = sevenZip;

                git.IsSelected = true;
                sevenZip.IsSelected = true;
                vm.UpdateSelectedCommand.ExecuteAsync(null).GetAwaiter().GetResult();

                Assert.Single(snapshotsDuringRun);
                Assert.Equal(PackageRowVisualState.Succeeded, git.RowVisualState);
                Assert.Equal(PackageRowVisualState.Idle, sevenZip.RowVisualState);
                Assert.Equal("Geannuleerd", sevenZip.Status);
                Assert.Contains("geannuleerd", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                CleanupTempDir(tempDir);
            }
        });
    }

    [Theory]
    [InlineData("Downloading https://cdn.example.com/setup.exe", "Downloaden...")]
    [InlineData("Downloaden van pakket...", "Downloaden...")]
    [InlineData("Successfully verified installer hash", "Verifiëren...")]
    [InlineData("Installatiebestand geverifieerd", "Verifiëren...")]
    [InlineData("Starting package install...", "Installeren...")]
    [InlineData("Starten van pakketinstallatie...", "Installeren...")]
    [InlineData("   -   ", null)]
    [InlineData("", null)]
    public void DetectUpdatePhaseLabel_RecognizesEnglishAndDutchPhases(string line, string? expected)
    {
        Assert.Equal(expected, MainViewModel.DetectUpdatePhaseLabel(line));
    }

    [Fact]
    public void PackageUpdateItem_PinAndSnapshot_KeepRowVisualStateInSync()
    {
        WpfTestHost.Run(() =>
        {
            var tempDir = CreateTempDir();
            try
            {
                var runner = new ControlledProcessRunner();
                var vm = CreateViewModel(tempDir, runner);

                var snapshot = new ScanSnapshot
                {
                    ScannedAt = DateTimeOffset.Now,
                    Items =
                    [
                        new ScanSnapshotItem
                        {
                            Name = "Git",
                            Id = "Git.Git",
                            CurrentVersion = "2.55.0",
                            AvailableVersion = "2.56.0",
                            IsPinned = true,
                            PinType = PinType.Blocking
                        },
                        new ScanSnapshotItem
                        {
                            Name = "GitHub CLI",
                            Id = "GitHub.cli",
                            CurrentVersion = "2.106.0",
                            AvailableVersion = "2.106.1",
                            IsPinned = true,
                            PinType = PinType.Gating,
                            PinnedVersion = "2.*"
                        },
                        new ScanSnapshotItem
                        {
                            Name = "7-Zip",
                            Id = "7zip.7zip",
                            CurrentVersion = "24.08",
                            AvailableVersion = "24.09",
                            IsPinned = false,
                            PinType = PinType.None
                        }
                    ],
                    Pins =
                    [
                        new PackagePinInfo { Id = "Git.Git", PinType = PinType.Blocking },
                        new PackagePinInfo { Id = "GitHub.cli", PinType = PinType.Gating, PinnedVersion = "2.*" }
                    ]
                };

                vm.LoadSnapshot(snapshot);

                var git = vm.Updates.Single(u => u.Id == "Git.Git");
                var gh = vm.Updates.Single(u => u.Id == "GitHub.cli");
                var sevenZip = vm.Updates.Single(u => u.Id == "7zip.7zip");

                Assert.Equal(PackageRowVisualState.Pinned, git.RowVisualState);
                Assert.True(git.IsUpdateBlockedByPin);
                Assert.False(vm.UpdateSinglePackageCommand.CanExecute(git));

                Assert.True(gh.IsPinned);
                Assert.False(gh.IsUpdateBlockedByPin);
                Assert.Equal(PackageRowVisualState.Idle, gh.RowVisualState);
                Assert.Equal("Beschikbaar", gh.Status);
                Assert.True(vm.UpdateSinglePackageCommand.CanExecute(gh));

                Assert.Equal(PackageRowVisualState.Idle, sevenZip.RowVisualState);
                Assert.True(vm.UpdateSinglePackageCommand.CanExecute(sevenZip));

                vm.ApplyUpdatedPins([]);
                Assert.Equal(PackageRowVisualState.Idle, git.RowVisualState);
                Assert.True(vm.UpdateSinglePackageCommand.CanExecute(git));
            }
            finally
            {
                CleanupTempDir(tempDir);
            }
        });
    }

    [Fact]
    public void ElevationAndHistoryStartup_SkipsAutoScanAndBuildsCorrectRunasArgs()
    {
        var withHistory = ElevationService.BuildRestartStartInfo(
            @"C:\Tools\AppProof.exe",
            ElevationService.OpenHistoryArgument);

        Assert.Equal(@"C:\Tools\AppProof.exe", withHistory.FileName);
        Assert.Equal("runas", withHistory.Verb);
        Assert.True(withHistory.UseShellExecute);
        Assert.Equal("--open-history", withHistory.Arguments);

        var withoutArgs = ElevationService.BuildRestartStartInfo(@"C:\Tools\AppProof.exe");
        Assert.Equal("runas", withoutArgs.Verb);
        Assert.Equal(string.Empty, withoutArgs.Arguments);

        WpfTestHost.Run(() =>
        {
            var tempDir = CreateTempDir();
            try
            {
                var runner = new ControlledProcessRunner();
                var settings = new SettingsService(tempDir);
                settings.SaveSettings(new AppSettings { AutoScanOnStartup = true });
                settings.SaveLastScan(new ScanSnapshot
                {
                    ScannedAt = DateTimeOffset.Now,
                    Items =
                    [
                        new ScanSnapshotItem
                        {
                            Name = "Git",
                            Id = "Git.Git",
                            CurrentVersion = "2.55.0",
                            AvailableVersion = "2.56.0"
                        }
                    ]
                });

                var wg = new WinGetService(runner);
                var ts = new TaskSchedulerService(runner);
                var cleanup = new CleanupService(ts, settings);
                var vm = new MainViewModel(wg, settings, ts, cleanup);

                vm.InitializeAsync(openedFromToast: false, skipAutoScanForHistory: true).GetAwaiter().GetResult();

                Assert.Empty(runner.Invocations);
                Assert.Single(vm.Updates);
                Assert.Equal("Git.Git", vm.Updates[0].Id);
            }
            finally
            {
                CleanupTempDir(tempDir);
            }
        });
    }

    [Theory]
    [InlineData("action=ai-clipboard-notice", true)]
    [InlineData("action=AI-CLIPBOARD-NOTICE", true)]
    [InlineData("action=open-updates", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void NotificationService_IsClipboardNoticeToastArgument_FiltersCorrectly(string? arg, bool expected)
    {
        Assert.Equal(expected, NotificationService.IsClipboardNoticeToastArgument(arg));
    }

    [Fact]
    public void PinAndUnpinActions_ExecuteSingleWinGetCommandWithoutExtraPinListOrExport()
    {
        WpfTestHost.Run(() =>
        {
            var tempDir = CreateTempDir();
            try
            {
                var runner = new ControlledProcessRunner
                {
                    Handler = (args, _, _) =>
                    {
                        if (args[0] == "upgrade" && args.Contains("--include-pinned"))
                        {
                            return Task.FromResult(new ProcessResult(0,
                                "Name        Id          Version  Available  Source\n" +
                                "--------------------------------------------------\n" +
                                "GitHub CLI  GitHub.cli  2.106.0  2.106.1    winget\n",
                                ""));
                        }

                        if (args[0] == "pin" && args[1] == "list")
                        {
                            return Task.FromResult(new ProcessResult(0, "There are no pins configured.", ""));
                        }

                        return Task.FromResult(new ProcessResult(0, "Pin updated", ""));
                    }
                };

                var vm = CreateViewModel(tempDir, runner);
                vm.ScanAsync().GetAwaiter().GetResult();
                var gh = Assert.Single(vm.Updates);

                // Clear scan invocations, then run PinMajorVersion -> MUST invoke exactly 1 command (winget pin add), NO pin list / export!
                runner.Invocations.Clear();
                vm.PinMajorVersionCommand.ExecuteAsync(gh).GetAwaiter().GetResult();

                var addCall = Assert.Single(runner.Invocations);
                Assert.Equal("pin", addCall[0]);
                Assert.Equal("add", addCall[1]);
                Assert.True(gh.IsPinned);
                Assert.Equal(PinType.Gating, gh.PinType);
                Assert.Equal("2.*", gh.PinnedVersion);
                Assert.False(gh.IsUpdateBlockedByPin);

                // RemovePin -> MUST invoke exactly 1 command (winget pin remove)!
                runner.Invocations.Clear();
                vm.RemovePinCommand.ExecuteAsync(gh).GetAwaiter().GetResult();

                var removeCall = Assert.Single(runner.Invocations);
                Assert.Equal("pin", removeCall[0]);
                Assert.Equal("remove", removeCall[1]);
                Assert.False(gh.IsPinned);
                Assert.Equal(PinType.None, gh.PinType);
            }
            finally
            {
                CleanupTempDir(tempDir);
            }
        });
    }
    [Fact]
    public void WpfVisualTree_OptieBCheckboxTrigger_GatingPin_CenteredColumns_AndRelativeProgressBars()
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
                var settings = new SettingsService(tempDir);
                settings.SaveSettings(new AppSettings { AutoScanOnStartup = false });
                var runner = new ControlledProcessRunner();
                var vm = CreateViewModel(tempDir, runner);
                vm.LoadSnapshot(new ScanSnapshot
                {
                    ScannedAt = DateTimeOffset.Now,
                    Items =
                    [
                        new ScanSnapshotItem
                        {
                            Name = "Git",
                            Id = "Git.Git",
                            CurrentVersion = "2.55.0",
                            AvailableVersion = "2.56.0",
                            IsPinned = false
                        },
                        new ScanSnapshotItem
                        {
                            Name = "GitHub CLI",
                            Id = "GitHub.cli",
                            CurrentVersion = "2.106.0",
                            AvailableVersion = "2.106.1",
                            IsPinned = true,
                            PinType = PinType.Gating,
                            PinnedVersion = "2.*"
                        },
                        new ScanSnapshotItem
                        {
                            Name = "7-Zip",
                            Id = "7zip.7zip",
                            CurrentVersion = "24.08",
                            AvailableVersion = "24.09",
                            IsPinned = true,
                            PinType = PinType.Blocking
                        }
                    ],
                    Pins =
                    [
                        new PackagePinInfo { Id = "GitHub.cli", PinType = PinType.Gating, PinnedVersion = "2.*" },
                        new PackagePinInfo { Id = "7zip.7zip", PinType = PinType.Blocking }
                    ]
                });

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

                    var dataGrid = FindVisualDescendants<DataGrid>(mainWindow).Single();
                    var bottomProgressBar = FindVisualDescendants<ProgressBar>(mainWindow)
                        .Single(p => p.Width == 380 && p.Height == 14);
                    Assert.NotNull(bottomProgressBar);

                    var baseHeaderStyle = (Style)Application.Current.FindResource("AppProofDataGridColumnHeaderStyle");
                    var centeredHeaderStyle = (Style)Application.Current.FindResource("AppProofCenteredColumnHeaderStyle");
                    var expectedHeaderBrush = (Brush)Application.Current.FindResource("AppProofHeaderTintBrush");

                    foreach (var headerName in new[] { "Naam", "Pakket-ID" })
                    {
                        var col = dataGrid.Columns.Single(c => Equals(c.Header, headerName));
                        Assert.Same(baseHeaderStyle, col.HeaderStyle);
                    }

                    foreach (var headerName in new[] { "Update", "Huidige versie", "Nieuwe versie", "Vastgepind", "Status" })
                    {
                        var col = dataGrid.Columns.Single(c => Equals(c.Header, headerName));
                        Assert.Same(centeredHeaderStyle, col.HeaderStyle);
                    }

                    // Every live rendered DataGridColumnHeader must have identical background, visible separator & BOTH left/right grippers!
                    var renderedHeaders = FindVisualDescendants<System.Windows.Controls.Primitives.DataGridColumnHeader>(dataGrid)
                        .Where(h => h.Column is not null)
                        .ToList();
                    Assert.Equal(7, renderedHeaders.Count);
                    foreach (var header in renderedHeaders)
                    {
                        Assert.Same(expectedHeaderBrush, header.Background);
                        Assert.NotNull(header.Template.FindName("RightSeparator", header));
                        Assert.NotNull(header.Template.FindName("PART_LeftHeaderGripper", header));
                        Assert.NotNull(header.Template.FindName("PART_RightHeaderGripper", header));
                    }

                    // Verify Geschiedenis toolbar button is wide enough (142px) so text never clips!
                    var historyButton = FindVisualDescendants<Button>(mainWindow)
                        .Single(b => b.Content is StackPanel sp && sp.Children.OfType<TextBlock>().Any(tb => tb.Text == "Geschiedenis"));
                    Assert.Equal(142d, historyButton.Width);

                    var git = vm.Updates[0];
                    var gh = vm.Updates[1];
                    var blocked = vm.Updates[2];

                    var gitRow = (DataGridRow)dataGrid.ItemContainerGenerator.ContainerFromItem(git);
                    var ghRow = (DataGridRow)dataGrid.ItemContainerGenerator.ContainerFromItem(gh);
                    var blockedRow = (DataGridRow)dataGrid.ItemContainerGenerator.ContainerFromItem(blocked);
                    Assert.NotNull(gitRow);
                    Assert.NotNull(ghRow);
                    Assert.NotNull(blockedRow);

                    gitRow.ApplyTemplate();
                    gitRow.UpdateLayout();
                    ghRow.ApplyTemplate();
                    ghRow.UpdateLayout();
                    blockedRow.ApplyTemplate();
                    blockedRow.UpdateLayout();

                    var gitUpdateButton = FindRowUpdateButton(gitRow);
                    var gitStatusText = FindRowCalmStatusText(gitRow);
                    var gitInlineProgress = FindRowInlineProgressBar(gitRow);
                    var gitSuccessBadge = FindRowBadgeBorder(gitRow, "Bijgewerkt");
                    var gitRebootBadge = FindRowBadgeBorder(gitRow, "Herstart nodig");
                    var gitFailedBadge = FindRowBadgeBorder(gitRow, "Mislukt");
                    var ghUpdateButton = FindRowUpdateButton(ghRow);
                    var blockedUpdateButton = FindRowUpdateButton(blockedRow);

                    // 1. Optie B: Clicking/highlighting a row does NOT show the Update button!
                    dataGrid.SelectedItem = git;
                    mainWindow.UpdateLayout();
                    Assert.Equal(Visibility.Visible, gitStatusText.Visibility);
                    Assert.Equal(Visibility.Collapsed, gitUpdateButton.Visibility);
                    Assert.Equal(HorizontalAlignment.Center, gitUpdateButton.HorizontalAlignment);
                    Assert.Equal(TextAlignment.Center, gitStatusText.TextAlignment);
                    Assert.False(gitInlineProgress.IsIndeterminate);

                    // 2. Checking ONLY Git (SelectedCount == 1) reveals the 1-click Update button on Git!
                    git.IsSelected = true;
                    mainWindow.UpdateLayout();
                    Assert.Equal(Visibility.Visible, gitUpdateButton.Visibility);
                    Assert.Equal(Visibility.Collapsed, gitStatusText.Visibility);

                    // 3. Unchecking Git IMMEDIATELY hides the Update button back to "Beschikbaar" (even while row stays highlighted)!
                    git.IsSelected = false;
                    mainWindow.UpdateLayout();
                    Assert.Equal(Visibility.Collapsed, gitUpdateButton.Visibility);
                    Assert.Equal(Visibility.Visible, gitStatusText.Visibility);

                    // 4. Checking BOTH Git and Gating-allowed GitHub CLI (SelectedCount == 2) hides per-row buttons (batch mode)!
                    git.IsSelected = true;
                    gh.IsSelected = true;
                    mainWindow.UpdateLayout();
                    Assert.Equal(Visibility.Collapsed, gitUpdateButton.Visibility);
                    Assert.Equal(Visibility.Collapsed, ghUpdateButton.Visibility);
                    Assert.NotNull(FindVisualDescendants<TextBlock>(mainWindow).FirstOrDefault(tb => tb.Text == "Update selectie (2)"));

                    // 5. Unchecking Git leaves ONLY Gating-allowed GitHub CLI checked -> Update button appears on GitHub CLI!
                    git.IsSelected = false;
                    mainWindow.UpdateLayout();
                    Assert.Equal(Visibility.Visible, ghUpdateButton.Visibility);
                    Assert.Equal(Visibility.Collapsed, gitUpdateButton.Visibility);
                    Assert.Equal(Visibility.Collapsed, blockedUpdateButton.Visibility);

                    // 6. Updating state -> inline RelativeTransform indeterminate animation starts cleanly!
                    gh.IsSelected = false;
                    git.RowVisualState = PackageRowVisualState.Updating;
                    git.UpdatePhaseText = "Downloaden...";
                    mainWindow.UpdateLayout();
                    Assert.Equal(Visibility.Collapsed, gitUpdateButton.Visibility);
                    Assert.True(gitInlineProgress.IsIndeterminate);

                    // Also exercise the main bottom ProgressBar's RelativeTransform indeterminate animation!
                    bottomProgressBar.IsIndeterminate = true;
                    mainWindow.UpdateLayout();
                    bottomProgressBar.IsIndeterminate = false;

                    // 7. Succeeded, RebootRequired, Failed badges (all centered!)
                    git.IsUpdated = true;
                    git.RowVisualState = PackageRowVisualState.Succeeded;
                    mainWindow.UpdateLayout();
                    Assert.Equal(Visibility.Visible, gitSuccessBadge.Visibility);
                    Assert.Equal(HorizontalAlignment.Center, gitSuccessBadge.HorizontalAlignment);
                    Assert.False(gitInlineProgress.IsIndeterminate);

                    git.RowVisualState = PackageRowVisualState.RebootRequired;
                    mainWindow.UpdateLayout();
                    Assert.Equal(Visibility.Visible, gitRebootBadge.Visibility);
                    Assert.Equal(HorizontalAlignment.Center, gitRebootBadge.HorizontalAlignment);

                    git.RowVisualState = PackageRowVisualState.Failed;
                    mainWindow.UpdateLayout();
                    Assert.Equal(Visibility.Visible, gitFailedBadge.Visibility);
                    Assert.Equal(HorizontalAlignment.Center, gitFailedBadge.HorizontalAlignment);

                    // 8. HistoryWindow constructs cleanly, has centered columns & full-width RelativeTransform ProgressBar!
                    var historyWindow = new HistoryWindow(
                        vm.WinGetService,
                        vm.HistoryService,
                        _ => { },
                        canRunWinGetOperations: () => true,
                        onRefreshMainAsync: () => Task.CompletedTask)
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -20000,
                        Top = -20000,
                        ShowInTaskbar = false,
                        ShowActivated = false,
                        Opacity = 0
                    };
                    historyWindow.Show();
                    try
                    {
                        historyWindow.UpdateLayout();

                        var historyProgressBar = FindVisualDescendants<ProgressBar>(historyWindow).Single();
                        historyProgressBar.IsIndeterminate = true;
                        historyWindow.UpdateLayout();
                        historyProgressBar.IsIndeterminate = false;

                        Assert.NotNull(FindVisualDescendants<TextBlock>(historyWindow).FirstOrDefault(tb => tb.Text == "Vorige versie terugzetten..."));
                        Assert.NotNull(FindVisualDescendants<TextBlock>(historyWindow).FirstOrDefault(tb => tb.Text is "Als Admin" or "Admin"));
                    }
                    finally
                    {
                        historyWindow.Close();
                    }

                    // Zero WPF data-binding errors across both windows!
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
    public void AllDataGridColumnSeparators_AreVisibleAndDraggableBothDirections_AcrossAllWindows()
    {
        WpfTestHost.Run(() =>
        {
            var tempDir = CreateTempDir();
            try
            {
                var runner = new ControlledProcessRunner();
                var vm = CreateViewModel(tempDir, runner);
                vm.Updates.Add(new PackageUpdateItem
                {
                    Name = "GitHub CLI",
                    Id = "GitHub.cli",
                    CurrentVersion = "2.106.0",
                    AvailableVersion = "2.106.1",
                    Source = "winget",
                    Status = "Beschikbaar"
                });

                // 1. MainWindow: verify every column is resizable, grippers visible, and dragging +40 / -25 moves BOTH width and right-edge X 1:1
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
                    var mainGrid = FindVisualDescendants<DataGrid>(mainWindow).Single();
                    AssertAllColumnsSmoothlyDraggable(mainGrid, mainWindow);
                }
                finally
                {
                    mainWindow.Close();
                }

                // 2. HistoryWindow: verify every column is resizable and draggable
                var historyWindow = new HistoryWindow(
                    vm.WinGetService,
                    vm.HistoryService,
                    _ => { },
                    canRunWinGetOperations: () => true,
                    onRefreshMainAsync: () => Task.CompletedTask)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -20000,
                    Top = -20000,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Opacity = 0
                };
                historyWindow.Show();
                try
                {
                    historyWindow.UpdateLayout();
                    var historyGrid = FindVisualDescendants<DataGrid>(historyWindow).Single();
                    AssertAllColumnsSmoothlyDraggable(historyGrid, historyWindow);
                }
                finally
                {
                    historyWindow.Close();
                }

                // 3. AllPinsWindow: verify every column is resizable and draggable
                var allPinsVm = new AllPinsViewModel(
                    vm.WinGetService,
                    [new PackagePinInfo { Id = "GitHub.cli", Name = "GitHub CLI", Version = "2.*", PinType = PinType.Gating }],
                    _ => { });
                var allPinsWindow = new AllPinsWindow(allPinsVm)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -20000,
                    Top = -20000,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Opacity = 0
                };
                allPinsWindow.Show();
                try
                {
                    allPinsWindow.UpdateLayout();
                    var pinsGrid = FindVisualDescendants<DataGrid>(allPinsWindow).Single();
                    AssertAllColumnsSmoothlyDraggable(pinsGrid, allPinsWindow);
                }
                finally
                {
                    allPinsWindow.Close();
                }
            }
            finally
            {
                CleanupTempDir(tempDir);
            }
        });
    }

    private static void AssertAllColumnsSmoothlyDraggable(DataGrid grid, Window owner)
    {
        Assert.True(DataGridColumnResizeBehavior.GetEnableSmoothResize(grid));
        Assert.True(grid.CanUserResizeColumns);

        var headers = FindVisualDescendants<DataGridColumnHeader>(grid)
            .Where(h => h.Column is not null)
            .OrderBy(h => h.Column!.DisplayIndex)
            .ToList();

        Assert.Equal(grid.Columns.Count, headers.Count);

        for (var i = 0; i < headers.Count; i++)
        {
            var header = headers[i];
            var column = header.Column!;
            Assert.True(column.CanUserResize, $"Column '{column.Header}' should have CanUserResize=True");

            var rightGripper = header.Template.FindName("PART_RightHeaderGripper", header) as Thumb;
            var leftGripper = header.Template.FindName("PART_LeftHeaderGripper", header) as Thumb;
            Assert.NotNull(rightGripper);
            Assert.NotNull(leftGripper);
            Assert.Equal(Visibility.Visible, rightGripper!.Visibility);
            if (i > 0)
            {
                Assert.Equal(Visibility.Visible, leftGripper!.Visibility);
            }

            // Simulate user pressing mouse down on right divider, then dragging +40px and -25px
            owner.UpdateLayout();
            var startWidth = column.ActualWidth;
            var startRightX = header.TranslatePoint(new Point(header.ActualWidth, 0), grid).X;

            DataGridColumnResizeBehavior.PrepareFromGripperSource(grid, rightGripper);
            rightGripper.RaiseEvent(new DragStartedEventArgs(0, 0));
            rightGripper.RaiseEvent(new DragDeltaEventArgs(40, 0));
            rightGripper.RaiseEvent(new DragCompletedEventArgs(40, 0, false));
            owner.UpdateLayout();

            var widerWidth = column.ActualWidth;
            var widerRightX = header.TranslatePoint(new Point(header.ActualWidth, 0), grid).X;
            Assert.True(widerWidth >= startWidth + 30,
                $"Column '{column.Header}' failed to widen on +40 drag (before={startWidth:F1}, after={widerWidth:F1})");
            Assert.True(widerRightX >= startRightX + 30,
                $"Column '{column.Header}' right divider stayed stuck on screen on +40 drag (beforeX={startRightX:F1}, afterX={widerRightX:F1})");

            DataGridColumnResizeBehavior.PrepareFromGripperSource(grid, rightGripper);
            rightGripper.RaiseEvent(new DragStartedEventArgs(0, 0));
            rightGripper.RaiseEvent(new DragDeltaEventArgs(-25, 0));
            rightGripper.RaiseEvent(new DragCompletedEventArgs(-25, 0, false));
            owner.UpdateLayout();

            var narrowerWidth = column.ActualWidth;
            Assert.True(narrowerWidth <= widerWidth - 15,
                $"Column '{column.Header}' failed to narrow on -25 drag (wider={widerWidth:F1}, narrower={narrowerWidth:F1})");
        }
    }
    [Fact]
    public async Task CleanupCliModes_RespectCleanupVsCleanupKeepData()
    {
        Assert.True(App.TryGetCleanupMode(["--cleanup"], out var deleteAll));
        Assert.True(deleteAll);

        Assert.True(App.TryGetCleanupMode(["--cleanup-keep-data"], out var deleteWhenKeeping));
        Assert.False(deleteWhenKeeping);

        Assert.False(App.TryGetCleanupMode(["--open-history"], out var deleteWhenNormal));
        Assert.False(deleteWhenNormal);

        // Verify CleanupService(deleteSettings: false) preserves %AppData%\AppProof while deleteSettings: true removes it
        var tempDir = CreateTempDir();
        try
        {
            var settingsService = new SettingsService(tempDir);
            settingsService.SaveSettings(new AppSettings { HideBetaVersions = false });
            var historyService = new HistoryService(tempDir);
            historyService.AppendEntry(new HistoryEntry
            {
                Action = "Update",
                AppName = "Git",
                PackageId = "Git.Git",
                FromVersion = "2.48.0",
                ToVersion = "2.49.0",
                Success = true
            });

            var runner = new ControlledProcessRunner();
            var cleanup = new CleanupService(new TaskSchedulerService(runner), settingsService);

            var keepResult = await cleanup.CleanupAsync(deleteSettings: false);
            Assert.True(keepResult.Succeeded);
            Assert.True(Directory.Exists(tempDir));
            Assert.Single(historyService.LoadHistory());

            var purgeResult = await cleanup.CleanupAsync(deleteSettings: true);
            Assert.True(purgeResult.Succeeded);
            Assert.False(Directory.Exists(tempDir));
        }
        finally
        {
            CleanupTempDir(tempDir);
        }
    }
    private static Button FindRowUpdateButton(DataGridRow row)
        => FindVisualDescendants<Button>(row)
            .Single(b => string.Equals(b.ToolTip as string, "Werk alleen deze app direct bij", StringComparison.Ordinal));

    private static TextBlock FindRowCalmStatusText(DataGridRow row)
        => FindVisualDescendants<TextBlock>(row)
            .First(tb => tb.Text is "Beschikbaar" or "Wachten..." or "Geannuleerd" || tb.Text.StartsWith("Vastgepind", StringComparison.Ordinal));

    private static ProgressBar FindRowInlineProgressBar(DataGridRow row)
        => FindVisualDescendants<ProgressBar>(row).Single();

    private static Border FindRowBadgeBorder(DataGridRow row, string badgeText)
        => FindVisualDescendants<Border>(row)
            .First(b => b.Child is StackPanel sp && sp.Children.OfType<TextBlock>().Any(tb => tb.Text == badgeText));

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

    private static MainViewModel CreateViewModel(string tempDir, IProcessRunner runner)
    {
        var wg = new WinGetService(runner);
        var settings = new SettingsService(tempDir);
        var taskScheduler = new TaskSchedulerService(runner);
        var cleanup = new CleanupService(taskScheduler, settings);
        var history = new HistoryService(tempDir);
        return new MainViewModel(wg, settings, taskScheduler, cleanup, history);
    }

    private static string CreateTempDir() => Path.Combine(Path.GetTempPath(), $"appproof-p7-{Guid.NewGuid():N}");

    private static void CleanupTempDir(string dir)
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
