using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SkyCam.Viewer.Controls;

/// <summary>
/// Shows an image fitted to the view or at a zoom relative to the <b>original</b> frame's pixels (so 100 % is one
/// camera pixel per screen pixel even while a reduced-size preview is on show). Mouse wheel zooms about the cursor,
/// dragging pans, double-click toggles fit / 100 %.
/// </summary>
public sealed class ZoomPanImage : ContentControl
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ImageSource), typeof(ZoomPanImage), new PropertyMetadata(null, (d, _) => ((ZoomPanImage)d).OnSourceChanged()));

    /// <summary>Width of the original frame in pixels (the shown bitmap may be smaller).</summary>
    public static readonly DependencyProperty OriginalWidthProperty = DependencyProperty.Register(
        nameof(OriginalWidth), typeof(int), typeof(ZoomPanImage), new PropertyMetadata(0, (d, _) => ((ZoomPanImage)d).ApplyZoom()));

    public static readonly DependencyProperty ZoomTextProperty = DependencyProperty.Register(
        nameof(ZoomText), typeof(string), typeof(ZoomPanImage), new PropertyMetadata("Fit"));

    private readonly ScrollViewer _scroll;
    private readonly Image _image;
    private readonly ScaleTransform _scale = new(1, 1);
    private bool _fit = true;
    private double _zoom = 1; // screen pixels per original pixel (device-independent)
    private Point? _dragStart;
    private Point _dragOffset;

    public ZoomPanImage()
    {
        _image = new Image { Stretch = Stretch.None, LayoutTransform = _scale, SnapsToDevicePixels = true };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        _scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new Grid { Children = { _image } },
            Focusable = false,
        };
        _scroll.SetResourceReference(BackgroundProperty, "Theme.ImageBackground");
        ((Grid)_scroll.Content).HorizontalAlignment = HorizontalAlignment.Center;
        ((Grid)_scroll.Content).VerticalAlignment = VerticalAlignment.Center;
        Content = _scroll;
        SizeChanged += (_, _) => ApplyZoom();
        _scroll.PreviewMouseWheel += OnWheel;
        _scroll.PreviewMouseLeftButtonDown += OnMouseDown;
        _scroll.PreviewMouseMove += OnMouseMove;
        _scroll.PreviewMouseLeftButtonUp += OnMouseUp;
    }

    public ImageSource? Source
    {
        get => (ImageSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public int OriginalWidth
    {
        get => (int)GetValue(OriginalWidthProperty);
        set => SetValue(OriginalWidthProperty, value);
    }

    /// <summary>"Fit (23 %)" or "100 %".</summary>
    public string ZoomText
    {
        get => (string)GetValue(ZoomTextProperty);
        private set => SetValue(ZoomTextProperty, value);
    }

    public void Fit()
    {
        _fit = true;
        ApplyZoom();
    }

    /// <summary>One original pixel per screen pixel, centred on the view's centre.</summary>
    public void ActualSize() => ZoomAbout(1 / PixelsPerDip(), new Point(_scroll.ViewportWidth / 2, _scroll.ViewportHeight / 2));

    public void ZoomBy(double factor) => ZoomAbout(_zoom * factor, new Point(_scroll.ViewportWidth / 2, _scroll.ViewportHeight / 2));

    private void OnSourceChanged()
    {
        _image.Source = Source;
        ApplyZoom();
    }

    /// <summary>Bitmap pixels per original pixel.</summary>
    private double BitmapToOriginal => Source is { } s && OriginalWidth > 0 && s.Width > 0 ? OriginalWidth / PixelWidth(s) : 1;

    private static double PixelWidth(ImageSource source) =>
        source is System.Windows.Media.Imaging.BitmapSource b ? b.PixelWidth : source.Width;

    private double PixelsPerDip() => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    private void ApplyZoom()
    {
        if (Source is not { } source)
        {
            return;
        }

        // The Image lays the bitmap out at its DPI size; correct that to one bitmap pixel per DIP first.
        var bitmapPixels = PixelWidth(source);
        var dipPerBitmapPixel = source.Width > 0 ? source.Width / bitmapPixels : 1;
        var originalWidthDip = bitmapPixels * BitmapToOriginal;
        var originalHeightDip = (source.Height / dipPerBitmapPixel) * BitmapToOriginal;
        if (_fit)
        {
            var w = Math.Max(1, ActualWidth - 2);
            var h = Math.Max(1, ActualHeight - 2);
            _zoom = Math.Min(w / originalWidthDip, h / originalHeightDip);
        }

        // Layout scale: from the bitmap's DIP size to original pixels × zoom.
        var scale = _zoom * BitmapToOriginal / dipPerBitmapPixel;
        _scale.ScaleX = scale;
        _scale.ScaleY = scale;
        var percent = (_zoom * PixelsPerDip() * 100).ToString("0", CultureInfo.InvariantCulture);
        ZoomText = _fit ? $"Fit ({percent} %)" : $"{percent} %";
    }

    private void ZoomAbout(double zoom, Point viewportPoint)
    {
        if (Source is null)
        {
            return;
        }

        zoom = Math.Clamp(zoom, 0.01, 32);
        var oldZoom = _zoom;
        var contentX = (_scroll.HorizontalOffset + viewportPoint.X) / oldZoom;
        var contentY = (_scroll.VerticalOffset + viewportPoint.Y) / oldZoom;
        _fit = false;
        _zoom = zoom;
        ApplyZoom();
        _scroll.UpdateLayout();
        _scroll.ScrollToHorizontalOffset((contentX * zoom) - viewportPoint.X);
        _scroll.ScrollToVerticalOffset((contentY * zoom) - viewportPoint.Y);
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        ZoomAbout(_zoom * (e.Delta > 0 ? 1.25 : 0.8), e.GetPosition(_scroll));
        e.Handled = true;
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            if (_fit)
            {
                ZoomAbout(1 / PixelsPerDip(), e.GetPosition(_scroll));
            }
            else
            {
                Fit();
            }

            e.Handled = true;
            return;
        }

        _dragStart = e.GetPosition(_scroll);
        _dragOffset = new Point(_scroll.HorizontalOffset, _scroll.VerticalOffset);
        _scroll.CaptureMouse();
        Cursor = Cursors.SizeAll;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is { } start && e.LeftButton == MouseButtonState.Pressed)
        {
            var p = e.GetPosition(_scroll);
            _scroll.ScrollToHorizontalOffset(_dragOffset.X - (p.X - start.X));
            _scroll.ScrollToVerticalOffset(_dragOffset.Y - (p.Y - start.Y));
        }
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        _scroll.ReleaseMouseCapture();
        Cursor = null;
    }
}
