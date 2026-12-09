using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ScopeCam.App.ViewModels;
using ScopeCam.Core;
using SkyCam.Presentation.Theming;

namespace ScopeCam.App;

public partial class MainWindow : Window
{
    /// <summary>How long closing waits for the cameras (and recorders) to stop before closing anyway.</summary>
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Each wheel notch zooms by this much.</summary>
    private const double WheelZoomStep = 1.25;

    private const int WmDeviceChange = 0x0219;
    private const int DbtDeviceArrival = 0x8000;
    private const int DbtDeviceRemoveComplete = 0x8004;
    private const int DbtDevNodesChanged = 0x0007;
    private static readonly TimeSpan DeviceChangeSettle = TimeSpan.FromSeconds(1);

    private readonly MainViewModel _viewModel;
    private readonly DispatcherTimer _statsTimer;
    private readonly DispatcherTimer _clockTimer;
    private DispatcherTimer? _deviceChangeTimer;
    private SettingsWindow? _settingsWindow;
    private CloseState _closeState;
    private WindowState _stateBeforeFullScreen;
    private bool _controlsBeforeFullScreen;
    private Point? _dragFrom;
    private bool _restoreMaximized;

    public MainWindow(MainViewModel viewModel, bool autoStart = false)
    {
        InitializeComponent();
        ThemeManager.Instance.Attach(this);
        _viewModel = viewModel;
        DataContext = viewModel;
        RestorePlacement();
        _statsTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            foreach (var pane in _viewModel.Panes)
            {
                pane.RefreshRecordStatus();
            }
        }, Dispatcher);
        _clockTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Normal,
            (_, _) => _viewModel.UpdateClock(DateTimeOffset.Now), Dispatcher);

        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.Layout))
            {
                ApplyLayout();
            }
        };
        ApplyLayout();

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

    // ---- Layout and splitter ----

    /// <summary>
    /// Both: the two columns share the width as the splitter left it. One camera: it gets all of it and the
    /// splitter goes. (Set here rather than bound, because the splitter writes the column widths itself.)
    /// </summary>
    private void ApplyLayout()
    {
        var layout = _viewModel.Layout;
        var ratio = ScopeSettings.ClampSplit(_viewModel.SplitRatio);
        var both = layout == ViewLayout.SideBySide;
        FinderColumn.Width = layout.Shows(ScopeCamera.Finder) ? new GridLength(both ? ratio : 1, GridUnitType.Star) : new GridLength(0);
        EyepieceColumn.Width = layout.Shows(ScopeCamera.Eyepiece) ? new GridLength(both ? 1 - ratio : 1, GridUnitType.Star) : new GridLength(0);
        Splitter.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
        FinderPicture.Visibility = layout.Shows(ScopeCamera.Finder) ? Visibility.Visible : Visibility.Collapsed;
        EyepiecePicture.Visibility = layout.Shows(ScopeCamera.Eyepiece) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        var finder = FinderColumn.ActualWidth;
        var eyepiece = EyepieceColumn.ActualWidth;
        if (finder + eyepiece > 0)
        {
            _viewModel.SplitRatio = ScopeSettings.ClampSplit(finder / (finder + eyepiece));
            ApplyLayout();
        }
    }

    private void OnSplitterDoubleClick(object sender, MouseButtonEventArgs e)
    {
        _viewModel.SplitRatio = 0.5;
        ApplyLayout();
        e.Handled = true;
    }

    // ---- Zoom and pan on a picture ----

    private static CameraPaneViewModel? PaneOf(object sender) =>
        sender is FrameworkElement { DataContext: CameraPaneViewModel pane } ? pane : null;

    private void OnViewSizeChanged(object sender, SizeChangedEventArgs e) => PushViewSize((FrameworkElement)sender);

    /// <summary>The first size can arrive before the picture knows its camera, so the camera is told again then.</summary>
    private void OnViewDataContextChanged(object sender, DependencyPropertyChangedEventArgs e) => PushViewSize((FrameworkElement)sender);

    private static void PushViewSize(FrameworkElement view)
    {
        if (view.DataContext is CameraPaneViewModel pane && view.ActualWidth > 0 && view.ActualHeight > 0)
        {
            var dpi = VisualTreeHelper.GetDpi(view);
            pane.SetViewSize(view.ActualWidth, view.ActualHeight, dpi.DpiScaleX);
        }
    }

    private void OnViewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (PaneOf(sender) is { } pane)
        {
            var at = e.GetPosition((IInputElement)sender);
            pane.ZoomAt(Math.Pow(WheelZoomStep, e.Delta / 120.0), at.X, at.Y);
            e.Handled = true;
        }
    }

    private void OnViewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (PaneOf(sender) is not { } pane)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            // Double-click: this camera alone, or both again.
            ((UIElement)sender).ReleaseMouseCapture();
            _dragFrom = null;
            _viewModel.ToggleAloneCommand.Execute(pane.Camera);
            e.Handled = true;
            return;
        }

        _dragFrom = e.GetPosition((IInputElement)sender);
        ((UIElement)sender).CaptureMouse();
    }

    private void OnViewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragFrom is not { } from || e.LeftButton != MouseButtonState.Pressed || PaneOf(sender) is not { } pane)
        {
            return;
        }

        var now = e.GetPosition((IInputElement)sender);
        pane.PanBy(now.X - from.X, now.Y - from.Y);
        _dragFrom = now;
    }

    private void OnViewMouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragFrom = null;
        ((UIElement)sender).ReleaseMouseCapture();
    }

    private void OnViewLostCapture(object sender, MouseEventArgs e) => _dragFrom = null;

    // ---- Toolbar ----

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_settingsWindow is { } open)
        {
            SkyCam.Presentation.SingleInstanceApp.BringForward(open);
            return;
        }

        _settingsWindow = new SettingsWindow(_viewModel) { Owner = this };
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
    }

    private void OnNightVisionClick(object sender, RoutedEventArgs e) => ThemeManager.Instance.ToggleNightVision();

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

    /// <summary>Full screen: no title bar or toolbar, the pictures fill the screen. Esc or F11 comes back.</summary>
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

    // ---- Remembered window place ----

    /// <summary>Puts the window back where it was, if that place is still on a screen (a monitor may have gone).</summary>
    private void RestorePlacement()
    {
        if (_viewModel.SavedWindow is not { } w)
        {
            return;
        }

        var visible = w.Left + 100 <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth
            && w.Left + w.Width - 100 >= SystemParameters.VirtualScreenLeft
            && w.Top >= SystemParameters.VirtualScreenTop - 10
            && w.Top + 40 <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;
        if (!visible)
        {
            return;
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = w.Left;
        Top = w.Top;
        Width = Math.Max(w.Width, MinWidth);
        Height = Math.Max(w.Height, MinHeight);
        _restoreMaximized = w.Maximized;
    }

    /// <summary>Where the window is (its normal size and place, even when maximised or full screen).</summary>
    private WindowPlacement? CurrentPlacement()
    {
        var bounds = WindowState == WindowState.Normal && !_viewModel.IsFullScreen ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (bounds.IsEmpty || !double.IsFinite(bounds.Width) || bounds.Width <= 0)
        {
            return null;
        }

        var maximized = _viewModel.IsFullScreen ? _stateBeforeFullScreen == WindowState.Maximized : WindowState == WindowState.Maximized;
        return new WindowPlacement(bounds.Left, bounds.Top, bounds.Width, bounds.Height, maximized);
    }

    // ---- Cameras plugged in and out ----

    /// <summary>
    /// Windows broadcasts WM_DEVICECHANGE whenever a device is added, removed, enabled or disabled. It comes in
    /// bursts, so the camera list is refreshed once things settle.
    /// </summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (_restoreMaximized)
        {
            WindowState = WindowState.Maximized;
        }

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

    // ---- Closing ----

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
                _settingsWindow?.Close();
                _viewModel.SaveDisplayState(CurrentPlacement(), _viewModel.IsFullScreen ? _controlsBeforeFullScreen : _viewModel.ShowControls);
                _ = ShutdownThenCloseAsync();
                return;
        }
    }

    private async Task ShutdownThenCloseAsync()
    {
        _statsTimer.Stop();
        _clockTimer.Stop();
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
