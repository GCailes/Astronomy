using OpenCvSharp;

namespace SkyCam.Presentation.Theming;

/// <summary>How preview images are coloured on screen.</summary>
public enum ImageTint
{
    /// <summary>As captured.</summary>
    Natural,

    /// <summary>Luminance in the red channel only (night vision).</summary>
    Red,
}

/// <summary>
/// Display-time colouring of preview images. Used only by the on-screen renderer: recordings, exports and
/// composites are never passed through it.
/// </summary>
public static class DisplayImageFilter
{
    /// <summary>
    /// Writes <paramref name="source"/> (8-bit; 1, 3 or 4 channels, BGR order) to <paramref name="destination"/> as
    /// 8-bit 3-channel BGR. <see cref="ImageTint.Red"/> puts the luminance (Rec. 601, as OpenCV's BGR2GRAY) times
    /// <paramref name="brightness"/> in the red channel and leaves green and blue at zero.
    /// <see cref="ImageTint.Natural"/> keeps the colours, scaled by <paramref name="brightness"/>.
    /// </summary>
    public static void Apply(Mat source, Mat destination, ImageTint tint, double brightness = 1.0)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        if (source.Depth() != MatType.CV_8U || source.Channels() is not (1 or 3 or 4))
        {
            throw new NotSupportedException("Only 8-bit images with 1, 3 or 4 channels can be shown.");
        }

        brightness = double.IsFinite(brightness) ? Math.Clamp(brightness, 0.0, 1.0) : 1.0;
        if (tint == ImageTint.Red)
        {
            using var luminance = new Mat();
            switch (source.Channels())
            {
                case 1:
                    source.ConvertTo(luminance, MatType.CV_8U, brightness);
                    break;
                default:
                    using (var gray = new Mat())
                    {
                        Cv2.CvtColor(source, gray, source.Channels() == 4 ? ColorConversionCodes.BGRA2GRAY : ColorConversionCodes.BGR2GRAY);
                        gray.ConvertTo(luminance, MatType.CV_8U, brightness);
                    }

                    break;
            }

            using var zeros = new Mat(source.Rows, source.Cols, MatType.CV_8UC1, Scalar.All(0));
            Cv2.Merge([zeros, zeros, luminance], destination);
            return;
        }

        switch (source.Channels())
        {
            case 1:
                Cv2.CvtColor(source, destination, ColorConversionCodes.GRAY2BGR);
                break;
            case 4:
                Cv2.CvtColor(source, destination, ColorConversionCodes.BGRA2BGR);
                break;
            default:
                source.CopyTo(destination);
                break;
        }

        if (brightness < 1.0)
        {
            destination.ConvertTo(destination, MatType.CV_8UC3, brightness);
        }
    }
}

/// <summary>
/// The current display tint and brightness for preview images, set by <see cref="ThemeManager"/>. Renderers redraw
/// their last image when it changes, so a still frame follows a theme switch at once.
/// </summary>
public static class ImageDisplay
{
    public static ImageTint Tint { get; private set; }

    public static double Brightness { get; private set; } = 1.0;

    /// <summary>Raised on the thread that changed the settings (the UI thread).</summary>
    public static event EventHandler? Changed;

    public static void Set(ImageTint tint, double brightness)
    {
        if (tint == Tint && brightness.Equals(Brightness))
        {
            return;
        }

        Tint = tint;
        Brightness = brightness;
        Changed?.Invoke(null, EventArgs.Empty);
    }
}
