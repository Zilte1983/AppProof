using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AppProof.Models;
using AppProof.Services;
using AppProof.ViewModels;

namespace AppProof.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly bool _openedFromToast;
    private readonly bool _openHistoryOnStartup;
    private readonly bool _openBackupOnStartup;

    public MainWindow(
        MainViewModel viewModel,
        bool openedFromToast = false,
        bool openHistoryOnStartup = false,
        bool openBackupOnStartup = false)
    {
        InitializeComponent();
        ThemeService.Instance.AttachWindow(this);
        _viewModel = viewModel;
        _openedFromToast = openedFromToast;
        _openHistoryOnStartup = openHistoryOnStartup;
        _openBackupOnStartup = openBackupOnStartup;
        DataContext = _viewModel;
        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.InitializeAsync(
            _openedFromToast,
            skipAutoScanForHistory: _openHistoryOnStartup || _openBackupOnStartup);

        if (_openHistoryOnStartup)
        {
            await OpenHistoryDialogAsync();
        }
        else if (_openBackupOnStartup)
        {
            await OpenBackupDialogAsync();
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _viewModel.CancelBackgroundTasks();
    }

    private void PinChoiceButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not PackageUpdateItem item || item.IsUpdated)
        {
            return;
        }

        var menu = BuildPinContextMenu(item);
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.HorizontalOffset = 0;
        menu.VerticalOffset = 2;
        button.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private void AskAiButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || !_viewModel.HasSelectedPackage)
        {
            return;
        }

        var menu = BuildAskAiContextMenu();
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.HorizontalOffset = 0;
        menu.VerticalOffset = 2;
        button.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private ContextMenu BuildAskAiContextMenu()
    {
        var menu = new ContextMenu();

        var geminiItem = new MenuItem
        {
            Header = Loc.Get("Ai_MenuOpenGemini"),
            Icon = CreateFluentMenuIcon("\uE774", "AppProofAccentTealBrush")
        };
        geminiItem.Click += (_, _) => _viewModel.AskWebAi("Gemini", AiAssistantService.GeminiUrl);

        var claudeItem = new MenuItem
        {
            Header = Loc.Get("Ai_MenuOpenClaude"),
            Icon = CreateFluentMenuIcon("\uE774", "AppProofAccentTealBrush")
        };
        claudeItem.Click += (_, _) => _viewModel.AskWebAi("Claude", AiAssistantService.ClaudeUrl);

        var chatGptItem = new MenuItem
        {
            Header = Loc.Get("Ai_MenuOpenChatGpt"),
            Icon = CreateFluentMenuIcon("\uE774", "AppProofAccentTealBrush")
        };
        chatGptItem.Click += (_, _) => _viewModel.AskWebAi("ChatGPT", AiAssistantService.ChatGptUrl);

        var copyPromptItem = new MenuItem
        {
            Header = Loc.Get("Ai_MenuCopyPrompt"),
            Icon = CreateFluentMenuIcon("\uE8C8", "AppProofPrimaryBlueBrush")
        };
        copyPromptItem.Click += (_, _) => _viewModel.CopyAiPrompt();

        menu.Items.Add(geminiItem);
        menu.Items.Add(claudeItem);
        menu.Items.Add(chatGptItem);
        menu.Items.Add(copyPromptItem);

        var localTools = _viewModel.AvailableLocalAiTools;
        if (localTools.Count > 0)
        {
            menu.Items.Add(new Separator());

            foreach (var tool in localTools)
            {
                var capturedTool = tool;
                var cliItem = new MenuItem
                {
                    Header = capturedTool.MenuLabel,
                    Icon = CreateFluentMenuIcon("\uE756", "AppProofAccentTealBrush")
                };
                cliItem.Click += (_, _) => _viewModel.AskLocalAiCli(capturedTool);
                menu.Items.Add(cliItem);
            }
        }

        return menu;
    }

    private void DataGridRow_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not DataGridRow row || row.Item is not PackageUpdateItem item || item.IsUpdated)
        {
            e.Handled = true;
            return;
        }

        row.ContextMenu = BuildPinContextMenu(item);
    }

    private ContextMenu BuildPinContextMenu(PackageUpdateItem item)
    {
        var menu = new ContextMenu();

        var noneItem = new MenuItem
        {
            Header = Loc.Get("Pin_MenuNone"),
            Icon = CreateActiveCheckIcon(!item.IsPinned),
            Command = _viewModel.RemovePinCommand,
            CommandParameter = item
        };

        var standardItem = new MenuItem
        {
            Header = Loc.Get("Pin_MenuStandard"),
            Icon = CreateActiveCheckIcon(item.IsPinned && item.PinType == PinType.Pinning),
            Command = _viewModel.PinStandardCommand,
            CommandParameter = item
        };

        var blockingItem = new MenuItem
        {
            Header = Loc.Get("Pin_MenuBlocking"),
            Icon = CreateActiveCheckIcon(item.IsPinned && item.PinType == PinType.Blocking),
            Command = _viewModel.PinBlockingCommand,
            CommandParameter = item
        };

        var majorItem = new MenuItem
        {
            Header = item.CanPinMajorVersion
                ? Loc.Format("Pin_MenuMajorAvailable", item.MajorVersionMask)
                : Loc.Get("Pin_MenuMajorUnavailable"),
            Icon = CreateActiveCheckIcon(item.IsPinned && item.PinType == PinType.Gating),
            Command = _viewModel.PinMajorVersionCommand,
            CommandParameter = item
        };

        menu.Items.Add(noneItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(standardItem);
        menu.Items.Add(blockingItem);
        menu.Items.Add(majorItem);

        return menu;
    }

    private static TextBlock? CreateActiveCheckIcon(bool isActive)
    {
        if (!isActive)
        {
            return null;
        }

        return CreateFluentMenuIcon("\uE73E", "AppProofAccentTealBrush");
    }

    private static TextBlock CreateFluentMenuIcon(string glyph, string brushResourceKey)
    {
        var icon = new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        icon.SetResourceReference(TextBlock.ForegroundProperty, brushResourceKey);
        return icon;
    }

    private void AllPinsButton_Click(object sender, RoutedEventArgs e)
    {
        var vm = new AllPinsViewModel(_viewModel.WinGetService, _viewModel.AllPins, _viewModel.AppendLog);
        var dialog = new AllPinsWindow(vm)
        {
            Owner = this
        };

        dialog.ShowDialog();

        if (vm.PinsChanged)
        {
            _viewModel.ApplyUpdatedPins(vm.Pins);
        }
    }

    private async void BackupButton_Click(object sender, RoutedEventArgs e)
    {
        await OpenBackupDialogAsync();
    }

    private async Task OpenBackupDialogAsync()
    {
        var dialog = new BackupWindow(
            _viewModel.BackupService,
            _viewModel.HistoryService,
            _viewModel.AppendLog,
            canRunWinGetOperations: () => !_viewModel.IsScanning && !_viewModel.IsUpdating,
            defaultBackupFolder: _viewModel.Settings.AutoBackupFolder)
        {
            Owner = this
        };

        dialog.ShowDialog();

        if (dialog.NeedsMainRefresh && !_viewModel.IsScanning && !_viewModel.IsUpdating)
        {
            await _viewModel.ScanAsync();
        }
    }

    private void ScheduleButton_Click(object sender, RoutedEventArgs e)
    {
        var vm = new ScheduleViewModel(
            _viewModel.TaskSchedulerService,
            _viewModel.SettingsService,
            _viewModel.CleanupService,
            _viewModel.Settings);

        var dialog = new ScheduleWindow(vm)
        {
            Owner = this
        };

        dialog.ShowDialog();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var vm = new SettingsViewModel(
            _viewModel.SettingsService,
            _viewModel.Settings,
            _viewModel.AppUpdateService,
            _viewModel.AvailableAppUpdate,
            onAppUpdateFound: _viewModel.ApplyDetectedAppUpdate);

        var dialog = new SettingsWindow(vm)
        {
            Owner = this
        };

        dialog.ShowDialog();
    }

    private async void HistoryButton_Click(object sender, RoutedEventArgs e)
    {
        await OpenHistoryDialogAsync();
    }

    private async Task OpenHistoryDialogAsync()
    {
        var dialog = new HistoryWindow(
            _viewModel.WinGetService,
            _viewModel.HistoryService,
            _viewModel.AppendLog,
            canRunWinGetOperations: () => !_viewModel.IsScanning && !_viewModel.IsUpdating,
            onRefreshMainAsync: () => _viewModel.ScanAsync())
        {
            Owner = this
        };

        dialog.ShowDialog();

        if (dialog.NeedsMainRefresh && !_viewModel.IsScanning && !_viewModel.IsUpdating)
        {
            await _viewModel.ScanAsync();
        }
    }

    private void FailedBadge_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PackageUpdateItem item }
            && _viewModel.InspectFailureCommand.CanExecute(item))
        {
            _viewModel.InspectFailureCommand.Execute(item);
            e.Handled = true;
        }
    }

    private void LogTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox textBox)
        {
            textBox.ScrollToEnd();
        }
    }
}
