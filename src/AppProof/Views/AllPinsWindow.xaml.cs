using System.Windows;
using AppProof.Services;
using AppProof.ViewModels;

namespace AppProof.Views;

public partial class AllPinsWindow : Window
{
    private readonly AllPinsViewModel _viewModel;

    public AllPinsWindow(AllPinsViewModel viewModel)
    {
        InitializeComponent();
        ThemeService.Instance.AttachWindow(this);
        _viewModel = viewModel;
        DataContext = _viewModel;
        Loaded += AllPinsWindow_Loaded;
    }

    private async void AllPinsWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.RefreshAsync();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = _viewModel.PinsChanged;
        Close();
    }
}
