using System.IO;
using AppProof.Models;
using AppProof.Services;
using AppProof.ViewModels;
using Xunit;

namespace AppProof.Tests;

public class HistoryAndRollbackTests
{
    private sealed class ScriptedProcessRunner : IProcessRunner
    {
        public List<IReadOnlyList<string>> Invocations { get; } = [];
        public Func<IReadOnlyList<string>, ProcessResult> Handler { get; set; } = _ => new ProcessResult(0, "", "");

        public Task<ProcessResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            Action<string>? onOutputLine = null,
            bool killOnCancel = true,
            CancellationToken cancellationToken = default)
        {
            Invocations.Add(arguments.ToList());
            var result = Handler(arguments);
            if (!string.IsNullOrWhiteSpace(result.StandardOutput))
            {
                onOutputLine?.Invoke(result.StandardOutput.Trim());
            }

            return Task.FromResult(result);
        }
    }

    [Fact]
    public void ParseShowVersionsOutput_ParsesEnglishAndDutchWithShortSeparator()
    {
        var englishRaw =
            "   - \r   \\ \rFound Git [Git.Git]\r\n" +
            "Version\r\n" +
            "--------\r\n" +
            "2.56.1.2\r\n" +
            "2.56.1\r\n" +
            "2.55.0\r\n";

        var englishVersions = WinGetOutputParser.ParseShowVersionsOutput(englishRaw);
        Assert.Equal(["2.56.1.2", "2.56.1", "2.55.0"], englishVersions);

        var dutchRaw =
            "Gevonden Git [Git.Git]\n" +
            "Versie\n" +
            "------\n" +
            "2.4.2\n" +
            "2.4.1\n";

        var dutchVersions = WinGetOutputParser.ParseShowVersionsOutput(dutchRaw);
        Assert.Equal(["2.4.2", "2.4.1"], dutchVersions);
    }

    [Fact]
    public void MatchAvailableVersion_SupportsExactAndTrailingZeroToleranceWithoutFalsePositives()
    {
        string[] available = ["2.5.0", "2.4.10", "2.4.1", "1.2.0.0"];

        Assert.Equal("2.4.1", WinGetOutputParser.MatchAvailableVersion("2.4.1", available));
        Assert.Equal("2.4.1", WinGetOutputParser.MatchAvailableVersion("2.4.1.0", available));
        Assert.Equal("1.2.0.0", WinGetOutputParser.MatchAvailableVersion("1.2", available));
        Assert.Null(WinGetOutputParser.MatchAvailableVersion("2.4.2", available));
        Assert.Null(WinGetOutputParser.MatchAvailableVersion("2.4.1.1", available));
    }

    [Fact]
    public void HistoryEntry_CanRollback_OnlyAllowsSuccessfulUpdateWithKnownFromVersion()
    {
        Assert.True(new HistoryEntry { Action = "Update", Success = true, FromVersion = "2.4.1", ToVersion = "2.5.0" }.CanRollback);
        Assert.False(new HistoryEntry { Action = "Rollback", Success = true, FromVersion = "2.5.0", ToVersion = "2.4.1" }.CanRollback);
        Assert.False(new HistoryEntry { Action = "Update", Success = false, FromVersion = "2.4.1", ToVersion = "2.5.0" }.CanRollback);
        Assert.False(new HistoryEntry { Action = "Update", Success = true, FromVersion = "", ToVersion = "2.5.0" }.CanRollback);
        Assert.False(new HistoryEntry { Action = "Update", Success = true, FromVersion = "Unknown", ToVersion = "2.5.0" }.CanRollback);
        Assert.False(new HistoryEntry { Action = "Update", Success = true, FromVersion = "< 2.4.1", ToVersion = "2.5.0" }.CanRollback);
    }

    [Fact]
    public void HistoryService_HandlesMissingCorruptAppendNewestFirstAndClear()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"appproof-history-{Guid.NewGuid():N}");
        try
        {
            var service = new HistoryService(tempDir);
            Assert.Empty(service.LoadHistory());

            // Corrupt file should never crash LoadHistory and should be recoverable on AppendEntry.
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(service.HistoryFilePath, "{ not valid json !!!");
            Assert.Empty(service.LoadHistory());

            var older = new HistoryEntry
            {
                Timestamp = new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero),
                Action = HistoryEntry.ActionUpdate,
                AppName = "Git",
                PackageId = "Git.Git",
                FromVersion = "2.55.0",
                ToVersion = "2.56.0",
                Success = true,
                ExitCode = 0
            };
            var newer = new HistoryEntry
            {
                Timestamp = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero),
                Action = HistoryEntry.ActionUpdate,
                AppName = "7-Zip",
                PackageId = "7zip.7zip",
                FromVersion = "24.08",
                ToVersion = "24.09",
                Success = true,
                ExitCode = 3010,
                RebootRequired = true
            };

            service.AppendEntry(older);
            service.AppendEntry(newer);

            var loaded = service.LoadHistory();
            Assert.Equal(2, loaded.Count);
            Assert.Equal("7zip.7zip", loaded[0].PackageId);
            Assert.Equal("Herstart vereist", loaded[0].StatusDisplay);
            Assert.Equal("Git.Git", loaded[1].PackageId);
            Assert.Equal("Geslaagd", loaded[1].StatusDisplay);

            service.ClearHistory();
            Assert.Empty(service.LoadHistory());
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
    public async Task RollbackPackageAsync_RunsUninstallWithoutPackageAgreementsThenInstallExactVersion()
    {
        var runner = new ScriptedProcessRunner
        {
            Handler = args => args[0] == "install"
                ? new ProcessResult(3010, "Successfully installed", "")
                : new ProcessResult(0, "Successfully uninstalled", "")
        };

        var service = new WinGetService(runner);
        var outcome = await service.RollbackPackageAsync("Git.Git", "2.55.0");

        Assert.True(outcome.Succeeded);
        Assert.True(outcome.RequiresReboot);
        Assert.True(outcome.UninstallSucceeded);
        Assert.Equal(2, runner.Invocations.Count);

        var uninstallArgs = runner.Invocations[0];
        Assert.Equal("uninstall", uninstallArgs[0]);
        Assert.Contains("--id", uninstallArgs);
        Assert.Contains("Git.Git", uninstallArgs);
        Assert.Contains("--exact", uninstallArgs);
        Assert.Contains("--silent", uninstallArgs);
        Assert.Contains("--accept-source-agreements", uninstallArgs);
        Assert.DoesNotContain("--accept-package-agreements", uninstallArgs);
        Assert.DoesNotContain("--allow-downgrade", uninstallArgs);

        var installArgs = runner.Invocations[1];
        Assert.Equal("install", installArgs[0]);
        Assert.Contains("--id", installArgs);
        Assert.Contains("Git.Git", installArgs);
        Assert.Contains("--exact", installArgs);
        Assert.Contains("--version", installArgs);
        Assert.Contains("2.55.0", installArgs);
        Assert.Contains("--silent", installArgs);
        Assert.Contains("--accept-package-agreements", installArgs);
        Assert.Contains("--accept-source-agreements", installArgs);
        Assert.DoesNotContain("--allow-downgrade", installArgs);
    }

    [Fact]
    public async Task RollbackPackageAsync_StopsBeforeInstallWhenUninstallIsCancelledByUac()
    {
        var runner = new ScriptedProcessRunner
        {
            Handler = _ => new ProcessResult(1223, "", "Operation canceled by user")
        };

        var service = new WinGetService(runner);
        var outcome = await service.RollbackPackageAsync("Git.Git", "2.55.0");

        Assert.False(outcome.Succeeded);
        Assert.False(outcome.UninstallSucceeded);
        Assert.Equal(1223, outcome.ExitCode);
        Assert.Contains("Geannuleerd door gebruiker", outcome.ErrorSummary);
        Assert.Single(runner.Invocations);
    }

    [Fact]
    public void MainViewModel_UpdateSelected_LogsCompletedUpdatesToHistoryJson()
    {
        RunOnStaThread(() =>
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"appproof-updhist-{Guid.NewGuid():N}");
            try
            {
                var runner = new ScriptedProcessRunner
                {
                    Handler = args =>
                    {
                        if (args[0] == "upgrade" && args.Contains("--include-pinned"))
                        {
                            return new ProcessResult(0,
                                "Name  Id       Version  Available  Source\n" +
                                "-------------------------------------------\n" +
                                "Git   Git.Git  2.55.0   2.56.0     winget\n",
                                "");
                        }

                        if (args[0] == "pin")
                        {
                            return new ProcessResult(0, "There are no pins configured.", "");
                        }

                        return new ProcessResult(3010, "Successfully installed", "");
                    }
                };

                var wg = new WinGetService(runner);
                var settings = new SettingsService(tempDir);
                var history = new HistoryService(tempDir);
                var taskScheduler = new TaskSchedulerService(runner);
                var cleanup = new CleanupService(taskScheduler, settings);
                var vm = new MainViewModel(wg, settings, taskScheduler, cleanup, history);

                vm.ScanAsync().GetAwaiter().GetResult();
                var git = Assert.Single(vm.Updates);
                git.IsSelected = true;

                vm.UpdateSelectedCommand.ExecuteAsync(null).GetAwaiter().GetResult();

                var entries = history.LoadHistory();
                var logged = Assert.Single(entries);
                Assert.Equal(HistoryEntry.ActionUpdate, logged.Action);
                Assert.Equal("Git", logged.AppName);
                Assert.Equal("Git.Git", logged.PackageId);
                Assert.Equal("2.55.0", logged.FromVersion);
                Assert.Equal("2.56.0", logged.ToVersion);
                Assert.True(logged.Success);
                Assert.Equal(3010, logged.ExitCode);
                Assert.True(logged.RebootRequired);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        });
    }

    [Fact]
    public void HistoryViewModel_FullGuidedRollbackWorkflow_MatchesTrailingZeroLogsAndOffersBlockingPin()
    {
        RunOnStaThread(() =>
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"appproof-rbvm-{Guid.NewGuid():N}");
            try
            {
                var runner = new ScriptedProcessRunner
                {
                    Handler = args =>
                    {
                        if (args[0] == "show" && args.Contains("--versions"))
                        {
                            return new ProcessResult(0, "Found App [Vendor.App]\nVersion\n--------\n2.5.0\n2.4.1\n", "");
                        }

                        return new ProcessResult(0, "OK", "");
                    }
                };

                var historyService = new HistoryService(tempDir);
                historyService.AppendEntry(new HistoryEntry
                {
                    Timestamp = DateTimeOffset.Now.AddMinutes(-5),
                    Action = HistoryEntry.ActionUpdate,
                    AppName = "Demo App",
                    PackageId = "Vendor.App",
                    FromVersion = "2.4.1.0",
                    ToVersion = "2.5.0",
                    Success = true,
                    ExitCode = 0
                });

                var mainRefreshed = false;
                var confirmCalls = new List<string>();
                var logs = new List<string>();

                var vm = new HistoryViewModel(
                    new WinGetService(runner),
                    historyService,
                    line => logs.Add(line),
                    canRunWinGetOperations: () => true,
                    confirmDialog: (title, _, _) =>
                    {
                        confirmCalls.Add(title);
                        return true;
                    },
                    infoDialog: (_, _, _) => { },
                    onRefreshMainAsync: () =>
                    {
                        mainRefreshed = true;
                        return Task.CompletedTask;
                    });

                vm.SelectedEntry = Assert.Single(vm.Entries);
                Assert.True(vm.CanRollbackSelected);

                vm.RollbackCommand.ExecuteAsync(null).GetAwaiter().GetResult();

                Assert.Equal(2, confirmCalls.Count);
                Assert.True(mainRefreshed);
                Assert.Equal(2, vm.Entries.Count);

                var rollbackEntry = vm.Entries[0];
                Assert.Equal(HistoryEntry.ActionRollback, rollbackEntry.Action);
                Assert.Equal("2.5.0", rollbackEntry.FromVersion);
                Assert.Equal("2.4.1", rollbackEntry.ToVersion);
                Assert.True(rollbackEntry.Success);

                // Verify sequence: show --versions, uninstall, install --version 2.4.1, pin add --blocking
                Assert.Equal(4, runner.Invocations.Count);
                Assert.Equal("show", runner.Invocations[0][0]);
                Assert.Equal("uninstall", runner.Invocations[1][0]);
                Assert.Equal("install", runner.Invocations[2][0]);
                Assert.Contains("2.4.1", runner.Invocations[2]);
                Assert.Equal("pin", runner.Invocations[3][0]);
                Assert.Contains("--blocking", runner.Invocations[3]);
                Assert.NotEmpty(logs);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        });
    }

    [Fact]
    public void HistoryViewModel_RollbackAbortsCleanlyWhenVersionNoLongerInWinGet()
    {
        RunOnStaThread(() =>
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"appproof-rbmissing-{Guid.NewGuid():N}");
            try
            {
                var runner = new ScriptedProcessRunner
                {
                    Handler = _ => new ProcessResult(0, "Found App [Vendor.App]\nVersion\n--------\n2.5.0\n", "")
                };

                var historyService = new HistoryService(tempDir);
                historyService.AppendEntry(new HistoryEntry
                {
                    Action = HistoryEntry.ActionUpdate,
                    AppName = "Demo App",
                    PackageId = "Vendor.App",
                    FromVersion = "2.3.0",
                    ToVersion = "2.5.0",
                    Success = true
                });

                string? shownMessage = null;
                var confirmCalled = false;

                var vm = new HistoryViewModel(
                    new WinGetService(runner),
                    historyService,
                    _ => { },
                    confirmDialog: (_, _, _) =>
                    {
                        confirmCalled = true;
                        return true;
                    },
                    infoDialog: (_, msg, _) => shownMessage = msg);

                vm.SelectedEntry = Assert.Single(vm.Entries);
                vm.RollbackCommand.ExecuteAsync(null).GetAwaiter().GetResult();

                Assert.False(confirmCalled);
                Assert.NotNull(shownMessage);
                Assert.Contains("2.3.0", shownMessage);
                Assert.Single(runner.Invocations);
                Assert.Single(vm.Entries);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        });
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            throw failure;
        }
    }
}
