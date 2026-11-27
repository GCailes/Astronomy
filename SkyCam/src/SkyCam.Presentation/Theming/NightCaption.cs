using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;

namespace SkyCam.Presentation.Theming;

/// <summary>
/// A title bar drawn by WPF in theme colours, used in night vision only. DWM can colour the caption background and
/// title text (see <see cref="TitleBar"/>) but always draws the minimise / maximise / close glyphs white in dark mode,
/// and white pixels are exactly what night vision must avoid. In night vision the window therefore swaps the OS
/// caption for this one (through <see cref="WindowChrome"/>); in Light and Dark the normal OS title bar is used.
/// </summary>
internal sealed class NightCaption : DockPanel
{
    private const double CaptionHeight = 32;

    private readonly Window _window;
    private readonly DockPanel _host = new();
    private readonly WindowChrome _chrome = new()
    {
        CaptionHeight = CaptionHeight,
        GlassFrameThickness = new Thickness(0),
        ResizeBorderThickness = SystemParameters.WindowResizeBorderThickness,
        CornerRadius = new CornerRadius(0),
        UseAeroCaptionButtons = false,
    };

    private readonly Path _maximiseGlyph;
    private readonly Button _maximise;
    private readonly Button _minimise;
    private bool _active;

    private NightCaption(Window window)
    {
        _window = window;
        Height = CaptionHeight;
        LastChildFill = true;
        SetResourceReference(BackgroundProperty, "Theme.WindowBackground");

        var close = CaptionButton("Close", "M0,0 L10,10 M10,0 L0,10", (_, _) => SystemCommands.CloseWindow(window));
        _maximiseGlyph = Glyph("M0.5,0.5 H9.5 V9.5 H0.5 Z");
        _maximise = CaptionButton("Maximise", null, (_, _) => ToggleMaximised());
        _maximise.Content = _maximiseGlyph;
        _minimise = CaptionButton("Minimise", "M0,5 H10", (_, _) => SystemCommands.MinimizeWindow(window));
        foreach (var button in new[] { close, _maximise, _minimise })
        {
            SetDock(button, Dock.Right);
            Children.Add(button);
        }

        var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        title.SetBinding(TextBlock.TextProperty, new Binding(nameof(Window.Title)) { Source = window });
        title.SetResourceReference(TextBlock.ForegroundProperty, "Theme.Text");
        Children.Add(title);

        SetDock(this, Dock.Top);
        window.StateChanged += (_, _) => UpdateForState();
    }

    /// <summary>Wraps <paramref name="window"/>'s content so the caption can sit above it.</summary>
    public static NightCaption Install(Window window)
    {
        var caption = new NightCaption(window) { Visibility = Visibility.Collapsed };
        var content = window.Content as UIElement;
        window.Content = null;
        caption._host.Children.Add(caption);
        if (content is not null)
        {
            caption._host.Children.Add(content);
        }

        window.Content = caption._host;
        return caption;
    }

    /// <summary>Shows this caption in place of the OS one (true), or restores the OS caption (false).</summary>
    public void Activate(bool active)
    {
        if (active == _active)
        {
            return;
        }

        _active = active;
        Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        WindowChrome.SetWindowChrome(_window, active ? _chrome : null);
        UpdateForState();
    }

    private void ToggleMaximised()
    {
        if (_window.WindowState == WindowState.Maximized)
        {
            SystemCommands.RestoreWindow(_window);
        }
        else
        {
            SystemCommands.MaximizeWindow(_window);
        }
    }

    /// <summary>
    /// A maximised chrome-less window overhangs the screen by its resize border; pad it back in. Also shows only the
    /// buttons the window's ResizeMode allows, as the OS caption does (a dialog with NoResize has only Close).
    /// </summary>
    private void UpdateForState()
    {
        _maximise.Visibility = _window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip ? Visibility.Visible : Visibility.Collapsed;
        _minimise.Visibility = _window.ResizeMode == ResizeMode.NoResize ? Visibility.Collapsed : Visibility.Visible;
        var maximised = _window.WindowState == WindowState.Maximized;
        var border = SystemParameters.WindowResizeBorderThickness;
        _host.Margin = _active && maximised
            ? new Thickness(border.Left + 4, border.Top + 4, border.Right + 4, border.Bottom + 4)
            : new Thickness(0);
        _maximiseGlyph.Data = Geometry.Parse(maximised ? "M2.5,0.5 H9.5 V7.5 M0.5,2.5 H7.5 V9.5 H0.5 Z" : "M0.5,0.5 H9.5 V9.5 H0.5 Z");
    }

    private static Button CaptionButton(string name, string? glyph, RoutedEventHandler click)
    {
        var button = new Button
        {
            Width = 46,
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            BorderThickness = new Thickness(0),
            Focusable = false,
            ToolTip = name,
            Content = glyph is null ? null : Glyph(glyph),
        };
        button.SetResourceReference(BackgroundProperty, "Theme.WindowBackground");
        AutomationProperties.SetName(button, name);
        WindowChrome.SetIsHitTestVisibleInChrome(button, true);
        button.Click += click;
        return button;
    }

    private static Path Glyph(string data)
    {
        var path = new Path
        {
            Data = Geometry.Parse(data),
            StrokeThickness = 1,
            Width = 10,
            Height = 10,
            SnapsToDevicePixels = true,
        };
        path.SetResourceReference(Shape.StrokeProperty, "Theme.Text");
        return path;
    }
}
