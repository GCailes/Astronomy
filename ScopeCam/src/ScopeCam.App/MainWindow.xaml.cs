using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using ScopeCam.App.ViewModels;
using SkyCam.Presentation.Theming;

namespace ScopeCam.App;

public partial class MainWindow : Window
{
    /// <summary>How long closing waits for the cameras (and recorders) to stop before closing anyway.</summary>
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(10);

    private const int WmDeviceChange = 0x0219;
    private const int DbtDeviceArrival = 0x8000;
    private const int DbtDeviceRemoveComplete = 0x8004;
    private const int DbtDevNodesChanged = 0x0007;
    private static readonly TimeSpan DeviceChangeSettle = TimeSpan.FromSeconds(1);

    private readonly MainViewModel _viewModel;
    private DispatcherTimer? _deviceChangeTimer;
    private readonly DispatcherTimer _statsTimer;
    private CloseState _closeState;
    private WindowState _stateBeforeFullScreen;
    private bool _controlsBeforeFullScreen;

    public MainWindow(MainViewModel viewModel, bool autoStart = false)
    {
        InitializeComponent();
        ThemeManager.Instance.Attach(this);
        _viewModel = viewModel;
        DataContext = viewModel;
        _statsTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            foreach (var pane in _viewModel.Panes)
            {
                pane.RefreshRecordStatus();
            }
        }, Dispatcher);
        Loaded += async (_, _) =>
        {
            await _viewModel.RefreshCamerasAsync().ConfigureAwait(true);
            if (autoStart)
            {
                await _viewModel.StartBothCommand.ExecuteAsync(null).ConfigureAwait(true);
            }
        };
    }

    private enum CloseState
    {
        Open,
        ShuttingDown,
        ReadyToClose,
    }

    /// <summary>Double-click a picture: that camera alone, or both again.</summary>
    private void OnPictureMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is FrameworkElement { DataContext: CameraPaneViewModel pane })
        {
            _viewModel.ToggleAloneCommand.Execute(pane.Camera);
            e.Handled = true;
        }
    }

    private void OnFullScreenClick(object sender, RoutedEventArgs e) => SetFullScreen(true);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.F11)
        {
            SetFullScreen(!_viewModel.IsFullScreen);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _viewModel.IsFullScreen)
        {
            SetFullScreen(false);
            e.Handled = true;
        }
    }

    /// <summary>Full screen: no title bar or controls, the pictures fill the screen. Esc or F11 comes back.</summary>
    private void SetFullScreen(bool on)
    {
        if (on == _viewModel.IsFullScreen)
        {
            return;
        }

        if (on)
        {
            _stateBeforeFullScreen = WindowState;
            _controlsBeforeFullScreen = _viewModel.ShowControls;
            _viewModel.ShowControls = false;

            // Normal first, so maximising a borderless window covers the taskbar too.
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = _stateBeforeFullScreen;
            _viewModel.ShowControls = _controlsBeforeFullScreen;
        }

        _viewModel.IsFullScreen = on;
    }

    /// <summary>
    /// Windows broadcasts WM_DEVICECHANGE whenever a device is added, removed, enabled or disabled. It comes in
    /// bursts, so the camera list is refreshed once things settle.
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
    /// The first close is cancelled while both cameras stop (recorders close their files and the cameras are
    /// released); the window then closes from a fresh dispatcher callback.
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
        _statsTimer.Stop();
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
                Trace.TraceWarning($"The cameras did not stop within {ShutdownTimeout.TotalSeconds:0} s; closing anyway.");
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Error while stopping the cameras during shutdown: {ex}");
        }
        finally
        {
            _closeState = CloseState.ReadyToClose;
            _ = Dispatcher.BeginInvoke(Close);
        }
    }
}
