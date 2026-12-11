using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using AppProof.Services;
using AppProof.ViewModels;
using Microsoft.Win32;

namespace AppProof.Views;

public partial class BackupWindow : Window
{
    private readonly BackupViewModel _viewModel;
    private readonly bool _autoScanOnLoad;
    private readonly string? _defaultBackupFolder;

    public BackupWindow(
        BackupService backupService,
        HistoryService historyService,
        Action<string> onLog,
        Func<bool> canRunWinGetOperations,
        bool autoScanOnLoad = true,
        string? defaultBackupFolder = null)
        : this(new BackupViewModel(backupService, historyService, onLog, canRunWinGetOperations), autoScanOnLoad, defaultBackupFolder)
    {
    }

    public BackupWindow(BackupViewModel viewModel, bool autoScanOnLoad = true, string? defaultBackupFolder = null)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _autoScanOnLoad = autoScanOnLoad;
        _defaultBackupFolder = defaultBackupFolder;
        DataContext = _viewModel;
        Loaded += BackupWindow_Loaded;
        Closing += BackupWindow_Closing;
    }

    public bool NeedsMainRefresh => _viewModel.NeedsMainRefresh;

    private async void BackupWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_autoScanOnLoad && _viewModel.WinGetPackages.Count == 0 && _viewModel.ScanPcCommand.CanExecute(null))
        {
            await _viewModel.ScanPcAsync();
        }
    }

    private void SaveBackupButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanSaveBackup)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "AppProof back-up opslaan",
            Filter = "AppProof / WinGet back-up (*.json)|*.json",
            DefaultExt = ".json",
            FileName = $"appproof-backup-{DateTime.Now:yyyy-MM-dd}.json",
            AddExtension = true
        };

        ApplyInitialBackupDirectory(dialog);

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            _viewModel.SaveBackupToFile(dialog.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"Het opslaan van de back-up is mislukt:\n{ex.Message}",
                "Back-up opslaan mislukt",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void LoadBackupButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsBusy)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "AppProof of WinGet back-up laden",
            Filter = "AppProof / WinGet back-up (*.json)|*.json|Alle bestanden (*.*)|*.*",
            CheckFileExists = true
        };

        ApplyInitialBackupDirectory(dialog);

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            _viewModel.LoadBackupFromFile(dialog.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"Het laden van het back-upbestand is mislukt:\n{ex.Message}",
                "Back-up laden mislukt",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void RestoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanRestoreSelected)
        {
            return;
        }

        var count = _viewModel.SelectedWinGetCount;
        var versionNote = _viewModel.IncludeVersions
            ? "Waar beschikbaar worden de opgeslagen exacte versies gebruikt."
            : "Van elke app wordt de nieuwste beschikbare versie geïnstalleerd.";

        var result = MessageBox.Show(
            this,
            $"Weet je zeker dat je {count} aangevinkte {(count == 1 ? "app" : "apps")} wilt installeren via WinGet?\n\n{versionNote}\nApps die al aanwezig zijn worden veilig overgeslagen.",
            "Apps installeren bevestigen",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.Yes);

        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        await _viewModel.RestoreSelectedAsync();
    }

    private void SaveChecklistButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanSaveChecklist)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Handmatige checklist opslaan",
            Filter = "Tekstbestand (*.txt)|*.txt",
            DefaultExt = ".txt",
            FileName = $"appproof-handmatig-{DateTime.Now:yyyy-MM-dd}.txt",
            AddExtension = true
        };

        ApplyInitialBackupDirectory(dialog);

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            _viewModel.SaveChecklistToFile(dialog.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"Het opslaan van de checklist is mislukt:\n{ex.Message}",
                "Checklist opslaan mislukt",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void ApplyInitialBackupDirectory(FileDialog dialog)
    {
        if (!string.IsNullOrWhiteSpace(_defaultBackupFolder) && Directory.Exists(_defaultBackupFolder))
        {
            dialog.InitialDirectory = _defaultBackupFolder;
        }
    }

    private void BackupWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_viewModel.IsBusy)
        {
            _viewModel.CancelActiveOperation();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void LogTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox textBox)
        {
            textBox.ScrollToEnd();
        }
    }
}
