using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCvSharp;

namespace SkyCam.Simulator.Services;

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

/// <summary>Downscales on a worker thread, then copies into a reused <see cref="WriteableBitmap"/> on the UI thread.</summary>
public sealed class FramePreviewRenderer : IFramePreviewRenderer
{
    private WriteableBitmap? _bitmap;

    public int MaxWidth { get; init; } = 1280;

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

    public ImageSource Render(Mat prepared)
    {
        var format = prepared.Channels() switch
        {
            1 => PixelFormats.Gray8,
            3 => PixelFormats.Bgr24,
            4 => PixelFormats.Bgra32,
            _ => throw new NotSupportedException($"{prepared.Channels()}-channel images are not supported."),
        };

        if (_bitmap is null || _bitmap.PixelWidth != prepared.Width || _bitmap.PixelHeight != prepared.Height || _bitmap.Format != format)
        {
            _bitmap = new WriteableBitmap(prepared.Width, prepared.Height, 96, 96, format, null);
        }

        var stride = (int)prepared.Step();
        _bitmap.WritePixels(new Int32Rect(0, 0, prepared.Width, prepared.Height), prepared.Data, stride * prepared.Height, stride);
        return _bitmap;
    }
}
