using OpenCvSharp;

namespace ScopeCam.Core;

/// <summary>Cuts the visible part of a camera picture out and scales it to the view, for display only.</summary>
/// <remarks>
/// Only the part on screen is scaled, to the view's own pixel size, so a 4K camera zoomed in shows its full detail
/// without the screen ever handling a 4K bitmap. Nothing written to disk passes through here.
/// </remarks>
public static class ViewRenderer
{
    /// <summary>
    /// A new 8-bit BGR image of <paramref name="viewWidth"/> × <paramref name="viewHeight"/> pixels: black, with the
    /// visible part of <paramref name="image"/> drawn where <paramref name="transform"/> puts it. The caller owns it.
    /// </summary>
    public static Mat Render(Mat image, ViewTransform transform, int viewWidth, int viewHeight)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(transform);
        ArgumentOutOfRangeException.ThrowIfLessThan(viewWidth, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(viewHeight, 1);

        var output = new Mat(viewHeight, viewWidth, MatType.CV_8UC3, Scalar.Black);
        if (image.Empty())
        {
            return output;
        }

        var g = transform.Layout(image.Width, image.Height, viewWidth, viewHeight);

        // Whole pixels of the source, and where exactly they land (so panning moves in whole camera pixels).
        var x0 = (int)Math.Floor(g.Source.X);
        var y0 = (int)Math.Floor(g.Source.Y);
        var x1 = Math.Min(image.Width, (int)Math.Ceiling(g.Source.X + g.Source.Width));
        var y1 = Math.Min(image.Height, (int)Math.Ceiling(g.Source.Y + g.Source.Height));
        if (x1 <= x0 || y1 <= y0)
        {
            return output;
        }

        var (dx0, dy0) = g.ImageToView(x0, y0);
        var (dx1, dy1) = g.ImageToView(x1, y1);
        var left = (int)Math.Round(dx0);
        var top = (int)Math.Round(dy0);
        var width = (int)Math.Round(dx1) - left;
        var height = (int)Math.Round(dy1) - top;
        if (width < 1 || height < 1)
        {
            return output;
        }

        using var roi = new Mat(image, new Rect(x0, y0, x1 - x0, y1 - y0));
        using var bgr = ToBgr8(roi);
        using var scaled = new Mat();
        var shrinking = width < bgr.Width;
        Cv2.Resize(bgr, scaled, new Size(width, height), 0, 0, shrinking ? InterpolationFlags.Area : InterpolationFlags.Linear);

        // The scaled part can stick out of the view by a pixel or so at the edges: copy only the overlap.
        var dest = new Rect(left, top, width, height) & new Rect(0, 0, viewWidth, viewHeight);
        if (dest.Width > 0 && dest.Height > 0)
        {
            using var from = new Mat(scaled, new Rect(dest.X - left, dest.Y - top, dest.Width, dest.Height));
            using var to = new Mat(output, dest);
            from.CopyTo(to);
        }

        return output;
    }

    private static Mat ToBgr8(Mat source)
    {
        var eight = source;
        if (source.Depth() != MatType.CV_8U)
        {
            eight = new Mat();
            var alpha = source.Depth() == MatType.CV_16U ? 1.0 / 256 : source.Depth() is MatType.CV_32F or MatType.CV_64F ? 255.0 : 1.0;
            source.ConvertTo(eight, MatType.CV_8U, alpha);
        }

        var result = new Mat();
        switch (eight.Channels())
        {
            case 3:
                eight.CopyTo(result);
                break;
            case 1:
                Cv2.CvtColor(eight, result, ColorConversionCodes.GRAY2BGR);
                break;
            case 4:
                Cv2.CvtColor(eight, result, ColorConversionCodes.BGRA2BGR);
                break;
            default:
                Cv2.CvtColor(eight, result, ColorConversionCodes.YUV2BGR_YUY2);
                break;
        }

        if (!ReferenceEquals(eight, source))
        {
            eight.Dispose();
        }

        return result;
    }
}
