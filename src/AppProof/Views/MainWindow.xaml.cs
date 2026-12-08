using System.Windows;
using System.Windows.Controls;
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
