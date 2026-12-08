using System.Windows;
using AppProof.ViewModels;

namespace AppProof.Views;

public partial class ScheduleWindow : Window
{
    private readonly ScheduleViewModel _viewModel;

    public ScheduleWindow(ScheduleViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;
        Loaded += ScheduleWindow_Loaded;
    }

    private async void ScheduleWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.LoadCurrentScheduleAsync();
    }

    private void CleanupButton_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            this,
            "Weet je zeker dat je de Windows Taakplanner-taak (AppProofCheck), meldingsregistratie en alle opgeslagen instellingen wilt verwijderen?",
            "AppProof opruimen",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer == MessageBoxResult.Yes && _viewModel.CleanupCommand.CanExecute(null))
        {
            _viewModel.CleanupCommand.Execute(null);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = _viewModel.SettingsSaved || _viewModel.CleanupExecuted;
        Close();
    }
}
