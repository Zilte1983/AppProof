using System.ComponentModel;
using System.Windows;
using AppProof.Services;
using AppProof.ViewModels;

namespace AppProof.Views;

public partial class HistoryWindow : Window
{
    private readonly HistoryViewModel _viewModel;

    public HistoryWindow(
        WinGetService winGetService,
        HistoryService historyService,
        Action<string> onLog,
        Func<bool> canRunWinGetOperations,
        Func<Task> onRefreshMainAsync)
    {
        InitializeComponent();
        ThemeService.Instance.AttachWindow(this);

        _viewModel = new HistoryViewModel(
            winGetService,
            historyService,
            onLog,
            canRunWinGetOperations,
            confirmDialog: ShowConfirmDialog,
            infoDialog: ShowInfoDialog,
            onRefreshMainAsync: onRefreshMainAsync);

        DataContext = _viewModel;
        Closing += HistoryWindow_Closing;
    }

    public bool NeedsMainRefresh => _viewModel.NeedsMainRefresh;

    private bool ShowConfirmDialog(string title, string message, bool isWarning)
    {
        var image = isWarning ? MessageBoxImage.Warning : MessageBoxImage.Question;
        var defaultResult = isWarning ? MessageBoxResult.No : MessageBoxResult.Yes;

        var result = MessageBox.Show(
            this,
            message,
            title,
            MessageBoxButton.YesNo,
            image,
            defaultResult);

        return result == MessageBoxResult.Yes;
    }

    private void ShowInfoDialog(string title, string message, bool isError)
    {
        MessageBox.Show(
            this,
            message,
            title,
            MessageBoxButton.OK,
            isError ? MessageBoxImage.Error : MessageBoxImage.Information);
    }

    private void HistoryWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_viewModel.IsBusy)
        {
            e.Cancel = true;
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsBusy)
        {
            return;
        }

        Close();
    }
}
