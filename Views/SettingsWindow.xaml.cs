using QuickFileWheel.ViewModels;
using Wpf.Ui.Controls;

namespace QuickFileWheel.Views;

/// <summary>
/// Iteration 1 placeholder window for application settings.
/// </summary>
public partial class SettingsWindow : FluentWindow
{
    public SettingsWindow(SettingsViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
    }
}
