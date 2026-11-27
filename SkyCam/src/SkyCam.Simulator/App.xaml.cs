using System.Windows;
using SkyCam.Core.Processes;
using SkyCam.Dialogs.Messages;
using SkyCam.Presentation;
using SkyCam.Presentation.Theming;
using SkyCam.Simulator.Services;
using SkyCam.Simulator.ViewModels;

namespace SkyCam.Simulator;

/// <summary>Composition root: builds the view model and shows the main window.</summary>
/// <remarks>
/// Command line: <c>--Scenario &lt;file&gt; --Mode Manual|Autonomous|Mixed --Seed &lt;n&gt; --Speed &lt;x&gt;
/// --Channel &lt;name&gt; --AutoStart true --Theme Light|Dark|NightVision</c>.
/// </remarks>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!SingleInstanceApp.Claim(this, SkyCamApps.Simulator))
        {
            Shutdown();
            return;
        }

        SimulatorOptions options;
        string? badCommandLine = null;
        try
        {
            options = SimulatorOptions.Parse(e.Args);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException)
        {
            badCommandLine = ex.Message;
            options = new SimulatorOptions();
        }

        // Theme first, so even the command-line error is shown in the saved theme (night vision included).
        ThemeManager.Instance.Initialize(this, options.Theme);
        if (badCommandLine is not null)
        {
            ThemedMessageBox.ShowSafely(null, $"Bad command line: {badCommandLine}", "SkyCam Simulator", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        var viewModel = new SimulatorViewModel(new WpfFileDialogService(), new FramePreviewRenderer(), TimeProvider.System, options);
        var window = new MainWindow(viewModel, options);
        MainWindow = window;
        window.Show();
    }
}
