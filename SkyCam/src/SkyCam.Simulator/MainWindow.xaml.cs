using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using SkyCam.Presentation.Theming;
using SkyCam.Simulator.ViewModels;

namespace SkyCam.Simulator;

public partial class MainWindow : Window
{
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);

    private readonly SimulatorViewModel _viewModel;
    private readonly SimulatorOptions _options;
    private bool _readyToClose;
    private bool _shuttingDown;

    public MainWindow(SimulatorViewModel viewModel, SimulatorOptions options)
    {
        InitializeComponent();
        ThemeManager.Instance.Attach(this);
        _viewModel = viewModel;
        _options = options;
        DataContext = viewModel;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_options.AutoStart)
        {
            await _viewModel.StartAsync();
        }
    }

    private void OnPreviewClicked(object sender, MouseButtonEventArgs e)
    {
        if (Preview.ActualWidth <= 0 || Preview.ActualHeight <= 0)
        {
            return;
        }

        var position = e.GetPosition(Preview);
        _viewModel.PlaceAt(position.X / Preview.ActualWidth, position.Y / Preview.ActualHeight);
    }

    /// <summary>Stops the simulation and the link before the window closes (see SkyCam.App's MainWindow).</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _readyToClose)
        {
            return;
        }

        e.Cancel = true;
        if (!_shuttingDown)
        {
            _shuttingDown = true;
            _ = ShutdownThenCloseAsync();
        }
    }

    private async Task ShutdownThenCloseAsync()
    {
        try
        {
            var stop = _viewModel.DisposeAsync().AsTask();
            if (await Task.WhenAny(stop, Task.Delay(ShutdownTimeout)).ConfigureAwait(true) == stop)
            {
                await stop.ConfigureAwait(true);
            }
            else
            {
                Trace.TraceWarning("The simulator did not stop in time; closing anyway.");
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Error while stopping the simulator: {ex}");
        }
        finally
        {
            _readyToClose = true;
            _ = Dispatcher.BeginInvoke(Close);
        }
    }
}
