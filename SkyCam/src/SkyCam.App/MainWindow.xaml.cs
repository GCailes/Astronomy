using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using SkyCam.App.ViewModels;
using SkyCam.Presentation.Theming;

namespace SkyCam.App;

public partial class MainWindow : Window
{
    /// <summary>How long shutdown waits for the source to stop before closing anyway.</summary>
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);

    private readonly MainViewModel _viewModel;
    private readonly AppOptions _options;
    private CloseState _closeState;

    public MainWindow(MainViewModel viewModel, AppOptions options)
    {
        InitializeComponent();
        ThemeManager.Instance.Attach(this);
        _viewModel = viewModel;
        _options = options;
        DataContext = viewModel;
        viewModel.ApplyStartupOptions(options);
        Loaded += OnLoaded;
    }

    private enum CloseState
    {
        Open,
        ShuttingDown,
        ReadyToClose,
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_options.AutoStart)
        {
            await _viewModel.StartAsync();
        }
    }

    /// <summary>
    /// The first close request is cancelled while the source is stopped (which releases the camera);
    /// the window is then closed again from a fresh dispatcher callback, once this Closing event has
    /// finished. Calling <see cref="Window.Close"/> from inside Closing is not allowed, and the stop
    /// can complete synchronously (e.g. when nothing is running).
    /// </summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel)
        {
            return;
        }

        switch (_closeState)
        {
            case CloseState.ReadyToClose:
                return;
            case CloseState.ShuttingDown:
                e.Cancel = true;
                return;
            default:
                e.Cancel = true;
                _closeState = CloseState.ShuttingDown;
                _ = ShutdownThenCloseAsync();
                return;
        }
    }

    private async Task ShutdownThenCloseAsync()
    {
        try
        {
            var stop = _viewModel.DisposeAsync().AsTask();
            var finished = await Task.WhenAny(stop, Task.Delay(ShutdownTimeout)).ConfigureAwait(true);
            if (finished == stop)
            {
                await stop.ConfigureAwait(true);
            }
            else
            {
                Trace.TraceWarning($"Source did not stop within {ShutdownTimeout.TotalSeconds:0} s; closing anyway.");
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Error while stopping the source during shutdown: {ex}");
        }
        finally
        {
            _closeState = CloseState.ReadyToClose;
            _ = Dispatcher.BeginInvoke(Close);
        }
    }
}
