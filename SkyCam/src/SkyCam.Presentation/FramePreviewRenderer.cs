using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCvSharp;
using SkyCam.Presentation.Theming;

namespace SkyCam.Presentation;

/// <summary>Turns frames into something the live view can show.</summary>
public interface IFramePreviewRenderer
{
    /// <summary>
    /// Off the UI thread: makes a small 8-bit copy of <paramref name="image"/> suitable for display.
    /// The caller owns (and disposes) the result.
    /// </summary>
    Mat Prepare(Mat image);

    /// <summary>On the UI thread: copies a prepared image into a bitmap for display.</summary>
    ImageSource Render(Mat prepared);
}

/// <summary>
/// Downscales on a worker thread, then copies into a reused <see cref="WriteableBitmap"/> on the UI thread.
/// </summary>
/// <remarks>
/// Every image shown by App, Simulator and Viewer passes through <see cref="Render"/>, which applies the display tint
/// (<see cref="ImageDisplay"/>: red-only and dimmed in night vision) to what goes on screen. The renderer keeps the
/// last image so that a theme or brightness change redraws it in place at once, even when no new frame is coming
/// (a paused viewer). Nothing written to disk passes through here.
/// </remarks>
public sealed class FramePreviewRenderer : IFramePreviewRenderer
{
    private readonly Mat _last = new();
    private readonly Mat _display = new();
    private WriteableBitmap? _bitmap;
    private bool _subscribed;

    private bool _tinted = true;

    public int MaxWidth { get; init; } = 1280;

    /// <summary>
    /// Whether pictures take the theme's tint (red in night vision; the default). When false they keep their own
    /// colours in every theme, still dimmed by the night-vision image brightness. For an app that lets the user choose
    /// per picture (ScopeCam); changing it redraws the last image.
    /// </summary>
    public bool Tinted
    {
        get => _tinted;
        set
        {
            if (_tinted != value)
            {
                _tinted = value;
                OnDisplayChanged(this, EventArgs.Empty);
            }
        }
    }

    public Mat Prepare(Mat image)
    {
        var scale = image.Width > MaxWidth ? (double)MaxWidth / image.Width : 1.0;
        var result = new Mat();
        if (scale < 1.0)
        {
            Cv2.Resize(image, result, new OpenCvSharp.Size(0, 0), scale, scale, InterpolationFlags.Area);
        }
        else
        {
            image.CopyTo(result);
        }

        if (result.Depth() != MatType.CV_8U)
        {
            var alpha = result.Depth() == MatType.CV_16U ? 1.0 / 256 : result.Depth() is MatType.CV_32F or MatType.CV_64F ? 255.0 : 1.0;
            var converted = new Mat();
            result.ConvertTo(converted, MatType.CV_8U, alpha);
            result.Dispose();
            result = converted;
        }

        if (result.Channels() is not (1 or 3 or 4))
        {
            var bgr = new Mat();
            Cv2.CvtColor(result, bgr, result.Channels() == 2 ? ColorConversionCodes.YUV2BGR_YUY2 : ColorConversionCodes.GRAY2BGR);
            result.Dispose();
            result = bgr;
        }

        return result;
    }

    /// <summary>Shows <paramref name="prepared"/> (8-bit, 1/3/4 channels) as a 24-bit BGR bitmap, tinted for the theme.</summary>
    public ImageSource Render(Mat prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        if (prepared.Channels() is not (1 or 3 or 4))
        {
            throw new NotSupportedException($"{prepared.Channels()}-channel images are not supported.");
        }

        if (!_subscribed)
        {
            ImageDisplay.Changed += OnDisplayChanged;
            _subscribed = true;
        }

        prepared.CopyTo(_last);
        return Draw();
    }

    private WriteableBitmap Draw()
    {
        DisplayImageFilter.Apply(_last, _display, _tinted ? ImageDisplay.Tint : ImageTint.Natural, ImageDisplay.Brightness);
        _bitmap = MatBitmap.WriteInto(_display, _bitmap);
        return _bitmap;
    }

    /// <summary>Redraws the last image into the same bitmap (same size and format), so bindings need no update.</summary>
    private void OnDisplayChanged(object? sender, EventArgs e)
    {
        if (_bitmap is null || _last.Empty())
        {
            return;
        }

        if (_bitmap.Dispatcher.CheckAccess())
        {
            Draw();
        }
        else
        {
            _bitmap.Dispatcher.BeginInvoke(Draw);
        }
    }
}
