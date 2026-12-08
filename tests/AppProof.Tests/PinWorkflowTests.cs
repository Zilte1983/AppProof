using System.IO;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using AppProof.Models;
using AppProof.Services;
using AppProof.ViewModels;
using Xunit;

namespace AppProof.Tests;

public class PinWorkflowTests
{
    private sealed class StatefulPinRunner : IProcessRunner
    {
        private readonly Dictionary<string, (string Type, string Version)> _pins = new(StringComparer.OrdinalIgnoreCase);

        public Task<ProcessResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            Action<string>? onOutputLine = null,
            bool killOnCancel = true,
            CancellationToken cancellationToken = default)
        {
            if (arguments.Count >= 1 && arguments[0] == "upgrade")
            {
                return Task.FromResult(new ProcessResult(0,
                    "Name  Id       Version  Available  Source\n" +
                    "-------------------------------------------\n" +
                    "Git   Git.Git  2.55.0   2.56.0     winget\n",
                    ""));
            }

            if (arguments.Count >= 2 && arguments[0] == "pin" && arguments[1] == "add")
            {
                var id = arguments[arguments.ToList().IndexOf("--id") + 1];
                if (arguments.Contains("--blocking"))
                {
                    _pins[id] = ("Blocking", "");
                }
                else if (arguments.Contains("--version"))
                {
                    var versionMask = arguments[arguments.ToList().IndexOf("--version") + 1];
                    _pins[id] = ("Gating", versionMask);
                }
                else
                {
                    _pins[id] = ("Pinning", "");
                }

                return Task.FromResult(new ProcessResult(0, "Pin added successfully", ""));
            }

            if (arguments.Count >= 2 && arguments[0] == "pin" && arguments[1] == "remove")
            {
                var id = arguments[arguments.ToList().IndexOf("--id") + 1];
                _pins.Remove(id);
                return Task.FromResult(new ProcessResult(0, "Pin removed successfully", ""));
            }

            if (arguments.Count >= 2 && arguments[0] == "pin" && arguments[1] == "list")
            {
                if (_pins.Count == 0)
                {
                    return Task.FromResult(new ProcessResult(0, "There are no pins configured.", ""));
                }

                var lines = new List<string>
                {
                    // Exact WinGet 1.29 single-space header layout
                    "Name Id      Version Source Pin type Pinned version",
                    "---------------------------------------------------"
                };

                foreach (var (id, info) in _pins)
                {
                    lines.Add($"Git  {id,-7} 2.55.0  winget {info.Type,-8} {info.Version}");
                }

                return Task.FromResult(new ProcessResult(0, string.Join("\n", lines) + "\n", ""));
            }

            return Task.FromResult(new ProcessResult(0, "", ""));
        }
    }

    [Fact]
    public void MainViewModel_AllFourPinStates_UpdateModelAndLabelsCorrectly()
    {
        RunOnStaThread(() =>
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"appproof-pinvm-{Guid.NewGuid():N}");
            try
            {
                var runner = new StatefulPinRunner();
                var wg = new WinGetService(runner);
                var settings = new SettingsService(tempDir);
                var taskScheduler = new TaskSchedulerService(runner);
                var cleanup = new CleanupService(taskScheduler, settings);
                var vm = new MainViewModel(wg, settings, taskScheduler, cleanup);

                vm.ScanAsync().GetAwaiter().GetResult();
                var git = Assert.Single(vm.Updates);
                Assert.False(git.IsPinned);
                Assert.Equal("Niet gepind", git.PinChoiceLabel);
                Assert.True(git.CanSelectForUpdate);

                // 1. Standaard pin
                vm.PinStandardCommand.ExecuteAsync(git).GetAwaiter().GetResult();
                Assert.True(git.IsPinned);
                Assert.Equal(PinType.Pinning, git.PinType);
                Assert.Equal("Standaard", git.PinChoiceLabel);
                Assert.False(git.CanSelectForUpdate);

                // 2. Hoofdversie (Gating 2.*)
                vm.PinMajorVersionCommand.ExecuteAsync(git).GetAwaiter().GetResult();
                Assert.True(git.IsPinned);
                Assert.Equal(PinType.Gating, git.PinType);
                Assert.Equal("2.*", git.PinnedVersion);
                Assert.Equal("2.*", git.PinChoiceLabel);

                // 3. Alles blokkeren (Blocking)
                vm.PinBlockingCommand.ExecuteAsync(git).GetAwaiter().GetResult();
                Assert.True(git.IsPinned);
                Assert.Equal(PinType.Blocking, git.PinType);
                Assert.Equal("Blokkeren", git.PinChoiceLabel);

                // 4. Niet gepind (verwijderen)
                vm.RemovePinCommand.ExecuteAsync(git).GetAwaiter().GetResult();
                Assert.False(git.IsPinned);
                Assert.Equal(PinType.None, git.PinType);
                Assert.Equal("Niet gepind", git.PinChoiceLabel);
                Assert.True(git.CanSelectForUpdate);

                // Quick toggle checkbox command: pin -> unpin
                vm.ToggleStandardPinCommand.ExecuteAsync(git).GetAwaiter().GetResult();
                Assert.True(git.IsPinned);
                Assert.Equal(PinType.Pinning, git.PinType);

                vm.ToggleStandardPinCommand.ExecuteAsync(git).GetAwaiter().GetResult();
                Assert.False(git.IsPinned);
                Assert.Equal(PinType.None, git.PinType);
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
    public void CheckBox_SetCurrentValue_PreservesOneWayBindingToIsPinned()
    {
        RunOnStaThread(() =>
        {
            var item = new PackageUpdateItem { Name = "Git", Id = "Git.Git", CurrentVersion = "2.55.0", AvailableVersion = "2.56.0" };
            var checkBox = new CheckBox { DataContext = item };
            checkBox.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(PackageUpdateItem.IsPinned))
            {
                Mode = BindingMode.OneWay
            });

            Assert.Equal(false, checkBox.IsChecked);

            // Simulate WPF CheckBox click toggling visually, then reverting with SetCurrentValue
            checkBox.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
            checkBox.SetCurrentValue(ToggleButton.IsCheckedProperty, item.IsPinned);
            Assert.Equal(false, checkBox.IsChecked);

            // Once WinGet finishes and sets item.IsPinned = true, the OneWay binding must still fire!
            item.IsPinned = true;
            Assert.Equal(true, checkBox.IsChecked);

            // And unpinning must uncheck it again!
            item.IsPinned = false;
            Assert.Equal(false, checkBox.IsChecked);
        });
    }

    [Fact]
    public void MainViewModel_AfterSuccessfulUpgrade_UpdatesCurrentVersionAndLocksRow()
    {
        RunOnStaThread(() =>
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"appproof-upgradevm-{Guid.NewGuid():N}");
            try
            {
                var runner = new StatefulPinRunner();
                var wg = new WinGetService(runner);
                var settings = new SettingsService(tempDir);
                var taskScheduler = new TaskSchedulerService(runner);
                var cleanup = new CleanupService(taskScheduler, settings);
                var vm = new MainViewModel(wg, settings, taskScheduler, cleanup);

                vm.ScanAsync().GetAwaiter().GetResult();
                var git = Assert.Single(vm.Updates);
                git.IsSelected = true;

                vm.UpdateSelectedCommand.ExecuteAsync(null).GetAwaiter().GetResult();

                Assert.True(git.IsUpdated);
                Assert.Equal("2.56.0", git.CurrentVersion);
                Assert.False(git.IsSelected);
                Assert.False(git.CanSelectForUpdate);
                Assert.False(git.CanModifyPin);
                Assert.False(vm.PinStandardCommand.CanExecute(git));
                Assert.False(vm.PinBlockingCommand.CanExecute(git));
                Assert.False(vm.PinMajorVersionCommand.CanExecute(git));
                Assert.False(vm.IsProgressVisible);

                vm.ToggleSelectAllCommand.Execute(null);
                Assert.False(git.IsSelected);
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
