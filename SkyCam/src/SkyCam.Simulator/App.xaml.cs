using System.Windows;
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
        SimulatorOptions options;
        try
        {
            options = SimulatorOptions.Parse(e.Args);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException)
        {
            MessageBox.Show($"Bad command line: {ex.Message}", "SkyCam Simulator", MessageBoxButton.OK, MessageBoxImage.Error);
            options = new SimulatorOptions();
        }

        ThemeManager.Instance.Initialize(this, options.Theme);
        var viewModel = new SimulatorViewModel(new WpfFileDialogService(), new FramePreviewRenderer(), TimeProvider.System, options);
        var window = new MainWindow(viewModel, options);
        MainWindow = window;
        window.Show();
    }
}
