using System.IO;
using System.Windows;
using AppProof.ViewModels;
using Microsoft.Win32;

namespace AppProof.Views;

public partial class ScheduleWindow : Window
{
    private readonly ScheduleViewModel _viewModel;
    private readonly bool _autoLoadOnLoaded;

    public ScheduleWindow(ScheduleViewModel viewModel, bool autoLoadOnLoaded = true)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _autoLoadOnLoaded = autoLoadOnLoaded;
        DataContext = _viewModel;
        Loaded += ScheduleWindow_Loaded;
    }

    private async void ScheduleWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_autoLoadOnLoaded)
        {
            await _viewModel.LoadCurrentScheduleAsync();
        }
    }

    private void BrowseBackupFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Kies vaste back-upmap voor AppProof",
            Multiselect = false
        };

        if (!string.IsNullOrWhiteSpace(_viewModel.AutoBackupFolder) && Directory.Exists(_viewModel.AutoBackupFolder))
        {
            dialog.InitialDirectory = _viewModel.AutoBackupFolder;
        }

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            _viewModel.AutoBackupFolder = dialog.FolderName;
        }
    }

    private void CleanupButton_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            this,
            "Weet je zeker dat je de Windows Taakplanner-taken (AppProofCheck en AppProofBackup), meldingsregistratie en alle opgeslagen instellingen wilt verwijderen?",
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
