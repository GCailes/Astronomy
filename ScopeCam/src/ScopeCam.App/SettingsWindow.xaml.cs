using System.Windows;
using System.Windows.Input;
using ScopeCam.App.ViewModels;
using SkyCam.Presentation.Theming;

namespace ScopeCam.App;

/// <summary>
/// The settings that needn't be on screen all the time: each camera's choice, resolution, exposure and gain, the
/// recordings folder and the theme. Not modal: the pictures stay live while it is open. Esc closes it (after any open drop-down).
/// </summary>
public partial class SettingsWindow : Window
{
    public SettingsWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        ThemeManager.Instance.Attach(this);
        DataContext = viewModel;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
