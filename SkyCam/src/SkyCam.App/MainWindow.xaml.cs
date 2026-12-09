using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using SkyCam.App.ViewModels;
using SkyCam.Presentation.Theming;

namespace SkyCam.App;

public partial class MainWindow : Window
{
    /// <summary>How long shutdown waits for the source to stop before closing anyway.</summary>
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);

    private const int WmDeviceChange = 0x0219;
    private const int DbtDeviceArrival = 0x8000;
    private const int DbtDeviceRemoveComplete = 0x8004;
    private const int DbtDevNodesChanged = 0x0007;
    private static readonly TimeSpan DeviceChangeSettle = TimeSpan.FromSeconds(1);

    private readonly MainViewModel _viewModel;
    private DispatcherTimer? _deviceChangeTimer;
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

        // The clock: checked a few times a second so the seconds change close to the real tick.
        viewModel.UpdateClock(DateTimeOffset.Now);
        _clockTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background,
            (_, _) => _viewModel.UpdateClock(DateTimeOffset.Now), Dispatcher);
        Closed += (_, _) => _clockTimer.Stop();
    }

    private readonly DispatcherTimer _clockTimer;

    private enum CloseState
    {
        Open,
        ShuttingDown,
        ReadyToClose,
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        var listing = _viewModel.RefreshCamerasAsync();
        if (_options.AutoStart)
        {
            await listing;
            await _viewModel.StartAsync();

            // An unattended start (--Record true --AutoStart true) keeps trying if the camera isn't ready yet.
            if (_viewModel.State == RunState.Stopped)
            {
                _viewModel.ReconnectIfRecording(_viewModel.Status);
            }
        }
    }

    /// <summary>
    /// Windows broadcasts WM_DEVICECHANGE / DBT_DEVNODES_CHANGED to top-level windows whenever a device is added,
    /// removed, enabled or disabled. It comes in bursts, so the camera list is refreshed once things settle.
    /// </summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _deviceChangeTimer = new DispatcherTimer(DeviceChangeSettle, DispatcherPriority.Background, OnDevicesSettled, Dispatcher);
        _deviceChangeTimer.Stop();
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmDeviceChange && (int)wParam is DbtDevNodesChanged or DbtDeviceArrival or DbtDeviceRemoveComplete)
        {
            _deviceChangeTimer?.Stop();
            _deviceChangeTimer?.Start();
        }

        return IntPtr.Zero;
    }

    private void OnDevicesSettled(object? sender, EventArgs e)
    {
        _deviceChangeTimer?.Stop();
        if (_closeState == CloseState.Open)
        {
            _ = _viewModel.RefreshCamerasAsync();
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
