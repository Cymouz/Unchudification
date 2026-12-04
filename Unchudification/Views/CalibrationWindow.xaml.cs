using System.Windows;
using Unchudification.ViewModels;

namespace Unchudification.Views;

public partial class CalibrationWindow : Window
{
    private readonly CalibrationViewModel _viewModel;

    public CalibrationWindow(CalibrationViewModel viewModel)
    {
        InitializeComponent();
        Unchudification.Services.DarkTitleBar.Apply(this);
        _viewModel = viewModel;
        DataContext = viewModel;
        viewModel.SaveRequested += (_, _) => DialogResult = true;
        // Release the camera and pose model whenever the window goes away.
        Closed += async (_, _) => await _viewModel.StopAsync();
    }
}
