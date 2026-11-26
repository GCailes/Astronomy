using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCvSharp;

namespace SkyCam.Presentation;

/// <summary>Conversions from OpenCV images and encoded bytes to WPF bitmaps.</summary>
public static class MatBitmap
{
    /// <summary>The WPF pixel format for an 8-bit image with 1, 3 or 4 channels.</summary>
    public static PixelFormat FormatOf(Mat image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.Depth() != MatType.CV_8U)
        {
            throw new NotSupportedException("Only 8-bit images can be shown; convert first (FramePreviewRenderer.Prepare does).");
        }

        return image.Channels() switch
        {
            1 => PixelFormats.Gray8,
            3 => PixelFormats.Bgr24,
            4 => PixelFormats.Bgra32,
            _ => throw new NotSupportedException($"{image.Channels()}-channel images are not supported."),
        };
    }

    /// <summary>Copies an 8-bit image into a new frozen bitmap, usable from any thread.</summary>
    public static BitmapSource ToBitmapSource(Mat image)
    {
        var format = FormatOf(image);
        using var continuous = image.IsContinuous() ? null : image.Clone();
        var source = continuous ?? image;
        var stride = (int)source.Step();
        var bitmap = BitmapSource.Create(source.Width, source.Height, 96, 96, format, null, source.Data, stride * source.Height, stride);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>Copies an 8-bit image into <paramref name="bitmap"/>, replacing it if the size or format differs.</summary>
    public static WriteableBitmap WriteInto(Mat image, WriteableBitmap? bitmap)
    {
        var format = FormatOf(image);
        if (bitmap is null || bitmap.PixelWidth != image.Width || bitmap.PixelHeight != image.Height || bitmap.Format != format)
        {
            bitmap = new WriteableBitmap(image.Width, image.Height, 96, 96, format, null);
        }

        var stride = (int)image.Step();
        bitmap.WritePixels(new Int32Rect(0, 0, image.Width, image.Height), image.Data, stride * image.Height, stride);
        return bitmap;
    }

    /// <summary>
    /// Decodes JPEG/PNG bytes with WPF's own codec into a frozen bitmap, optionally scaled to
    /// <paramref name="decodePixelWidth"/> while decoding.
    /// </summary>
    public static BitmapSource DecodeEncoded(byte[] bytes, int decodePixelWidth = 0)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        using var stream = new MemoryStream(bytes, writable: false);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = decodePixelWidth;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
