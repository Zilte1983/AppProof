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
        ThemeService.Instance.AttachWindow(this);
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
            Title = Loc.Get("Backup_SaveDialogTitle"),
            Filter = Loc.Get("Backup_SaveDialogFilter"),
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
                Loc.Format("Backup_SaveFailedBody", ex.Message),
                Loc.Get("Backup_SaveFailedTitle"),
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
            Title = Loc.Get("Backup_LoadDialogTitle"),
            Filter = Loc.Get("Backup_LoadDialogFilter"),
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
                Loc.Format("Backup_LoadFailedBody", ex.Message),
                Loc.Get("Backup_LoadFailedTitle"),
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
            ? Loc.Get("Backup_RestoreConfirmVersionExact")
            : Loc.Get("Backup_RestoreConfirmVersionLatest");
        var appNoun = count == 1
            ? Loc.Get("Backup_RestoreConfirmAppSingular")
            : Loc.Get("Backup_RestoreConfirmAppPlural");

        var result = MessageBox.Show(
            this,
            Loc.Format("Backup_RestoreConfirmBody", count, appNoun, versionNote),
            Loc.Get("Backup_RestoreConfirmTitle"),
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
            Title = Loc.Get("Backup_ChecklistSaveDialogTitle"),
            Filter = Loc.Get("Backup_ChecklistSaveDialogFilter"),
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
                Loc.Format("Backup_ChecklistSaveFailedBody", ex.Message),
                Loc.Get("Backup_ChecklistSaveFailedTitle"),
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
