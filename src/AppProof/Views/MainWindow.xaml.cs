using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AppProof.Models;
using AppProof.ViewModels;

namespace AppProof.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly bool _openedFromToast;

    public MainWindow(MainViewModel viewModel, bool openedFromToast = false)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _openedFromToast = openedFromToast;
        DataContext = _viewModel;
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.InitializeAsync(_openedFromToast);
    }

    private void StandardPinCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox checkBox || checkBox.Tag is not PackageUpdateItem item)
        {
            return;
        }

        // Revert visual toggle using SetCurrentValue so the OneWay Binding stays attached
        // and updates cleanly once WinGet finishes.
        checkBox.SetCurrentValue(ToggleButton.IsCheckedProperty, item.IsPinned);
        e.Handled = true;

        if (_viewModel.ToggleStandardPinCommand.CanExecute(item))
        {
            _viewModel.ToggleStandardPinCommand.Execute(item);
        }
    }

    private void PinChoiceButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not PackageUpdateItem item)
        {
            return;
        }

        var menu = BuildPinContextMenu(item);
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void DataGridRow_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not DataGridRow row || row.Item is not PackageUpdateItem item)
        {
            return;
        }

        row.ContextMenu = BuildPinContextMenu(item);
    }

    private ContextMenu BuildPinContextMenu(PackageUpdateItem item)
    {
        var menu = new ContextMenu();

        var noneItem = new MenuItem
        {
            Header = "Niet gepind (pin verwijderen)",
            Icon = CreateActiveCheckIcon(!item.IsPinned),
            Command = _viewModel.RemovePinCommand,
            CommandParameter = item
        };

        var standardItem = new MenuItem
        {
            Header = "Standaard pin (overslaan bij updates)",
            Icon = CreateActiveCheckIcon(item.IsPinned && item.PinType == PinType.Pinning),
            Command = _viewModel.PinStandardCommand,
            CommandParameter = item
        };

        var blockingItem = new MenuItem
        {
            Header = "Alle updates blokkeren (Blocking)",
            Icon = CreateActiveCheckIcon(item.IsPinned && item.PinType == PinType.Blocking),
            Command = _viewModel.PinBlockingCommand,
            CommandParameter = item
        };

        var majorItem = new MenuItem
        {
            Header = item.CanPinMajorVersion
                ? $"Vastpinnen op huidige hoofdversie ({item.MajorVersionMask})"
                : "Vastpinnen op huidige hoofdversie (niet beschikbaar)",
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

        return new TextBlock
        {
            Text = "\uE73E",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 12,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#22D6CB")),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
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

    private void LogTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox textBox)
        {
            textBox.ScrollToEnd();
        }
    }
}
