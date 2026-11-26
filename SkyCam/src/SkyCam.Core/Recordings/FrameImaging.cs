using OpenCvSharp;

namespace SkyCam.Core.Recordings;

/// <summary>Mean and standard deviation of an image's brightness (grey levels, 0–255 for 8-bit images).</summary>
public readonly record struct ImageStatistics(double Mean, double StdDev, int Width, int Height)
{
    /// <summary>Measures the image's brightness (converted to grey if it has colour).</summary>
    public static ImageStatistics Measure(Mat image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.Empty())
        {
            return default;
        }

        if (image.Channels() == 1)
        {
            Cv2.MeanStdDev(image, out var m, out var s);
            return new ImageStatistics(m.Val0, s.Val0, image.Width, image.Height);
        }

        using var grey = new Mat();
        Cv2.CvtColor(image, grey, image.Channels() == 4 ? ColorConversionCodes.BGRA2GRAY : ColorConversionCodes.BGR2GRAY);
        Cv2.MeanStdDev(grey, out var mean, out var std);
        return new ImageStatistics(mean.Val0, std.Val0, image.Width, image.Height);
    }
}

/// <summary>Decoding recorded frames, optionally at reduced size (fast: the JPEG decoder skips detail).</summary>
public static class FrameImaging
{
    /// <summary>
    /// Decodes JPEG (or PNG …) bytes to an 8-bit BGR image. <paramref name="reduction"/> 2, 4 or 8 decodes at
    /// 1/2, 1/4 or 1/8 size, several times faster for a 4K JPEG; 1 decodes at full size. Returns null if the bytes
    /// can't be decoded.
    /// </summary>
    public static Mat? Decode(byte[] bytes, int reduction = 1)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var mode = reduction switch
        {
            >= 8 => ImreadModes.ReducedColor8,
            >= 4 => ImreadModes.ReducedColor4,
            >= 2 => ImreadModes.ReducedColor2,
            _ => ImreadModes.Color,
        };

        var mat = Cv2.ImDecode(bytes, mode);
        if (mat.Empty())
        {
            mat.Dispose();
            return null;
        }

        return mat;
    }

    /// <summary>The largest power-of-two reduction (1, 2, 4 or 8) that keeps the width at least <paramref name="minWidth"/>.</summary>
    public static int ReductionFor(int fullWidth, int minWidth)
    {
        var reduction = 1;
        while (reduction < 8 && fullWidth / (reduction * 2) >= minWidth)
        {
            reduction *= 2;
        }

        return reduction;
    }
}
