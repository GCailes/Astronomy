using System.Windows;
using SkyCam.Core.Processes;
using SkyCam.Dialogs.Messages;
using SkyCam.Presentation;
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
        if (!SingleInstanceApp.Claim(this, SkyCamApps.Viewer))
        {
            Shutdown();
            return;
        }

        ViewerOptions options;
        string? badCommandLine = null;
        try
        {
            options = ViewerOptions.Parse(e.Args);
        }
        catch (ArgumentException ex)
        {
            badCommandLine = ex.Message;
            options = new ViewerOptions();
        }

        // Theme first, so even the command-line error is shown in the saved theme (night vision included).
        ThemeManager.Instance.Initialize(this, options.Theme);
        if (badCommandLine is not null)
        {
            ThemedMessageBox.ShowSafely(null, $"Bad command line: {badCommandLine}", "SkyCam Viewer", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        var viewModel = new MainViewModel(new WpfShellService(), ViewerSettings.Load());
        var window = new MainWindow(viewModel, options);
        MainWindow = window;
        window.Show();
    }
}
