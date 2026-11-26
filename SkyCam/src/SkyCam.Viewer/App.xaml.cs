using System.Windows;
using SkyCam.Presentation.Theming;
using SkyCam.Viewer.Services;
using SkyCam.Viewer.ViewModels;

namespace SkyCam.Viewer;

/// <summary>Composition root: reads the command line and saved settings, builds the view model and shows the window.</summary>
/// <remarks>Command line: <c>--Root &lt;path&gt; --Session &lt;path&gt; --Output &lt;path&gt; --Follow true --Theme Light|Dark|NightVision</c>.</remarks>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ViewerOptions options;
        try
        {
            options = ViewerOptions.Parse(e.Args);
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show($"Bad command line: {ex.Message}", "SkyCam Viewer", MessageBoxButton.OK, MessageBoxImage.Error);
            options = new ViewerOptions();
        }

        ThemeManager.Instance.Initialize(this, options.Theme);
        var viewModel = new MainViewModel(new WpfShellService(), ViewerSettings.Load());
        var window = new MainWindow(viewModel, options);
        MainWindow = window;
        window.Show();
    }
}
