using OpenCvSharp;
using SkyCam.Tools.CameraProbe.Model;

namespace SkyCam.Tools.CameraProbe.Analysis;

/// <summary>Picks the brightest region that is stable across frames and not clipped (e.g. a lit desk, not a flickering display).</summary>
public static class BrightRegion
{
    public const int Columns = 16;
    public const int Rows = 9;

    public static Rect Choose(IReadOnlyList<Mat> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        var w = frames[0].Width;
        var h = frames[0].Height;
        var cw = w / Columns;
        var ch = h / Rows;
        var means = new double[Columns * Rows, frames.Count];
        for (var f = 0; f < frames.Count; f++)
        {
            using var gray = new Mat();
            Cv2.CvtColor(frames[f], gray, ColorConversionCodes.BGR2GRAY);
            using var small = new Mat();
            Cv2.Resize(gray, small, new Size(Columns, Rows), 0, 0, InterpolationFlags.Area);
            for (var r = 0; r < Rows; r++)
            {
                for (var c = 0; c < Columns; c++)
                {
                    means[(r * Columns) + c, f] = small.At<byte>(r, c);
                }
            }
        }

        var values = new List<(int Cell, double Mean, double Cv)>();
        for (var i = 0; i < Columns * Rows; i++)
        {
            var row = Enumerable.Range(0, frames.Count).Select(f => means[i, f]).ToList();
            var mean = row.Average();
            var cv = mean > 0 ? ChangeDetector.Noise(row) / mean : 1;
            values.Add((i, mean, cv));
        }

        var best = SelectCell(values);
        return new Rect(best % Columns * cw, best / Columns * ch, cw, ch);
    }

    /// <summary>The brightest cell with a mean in 30–230 and frame-to-frame variation under 3 %, else the brightest unclipped, else the brightest.</summary>
    public static int SelectCell(IReadOnlyList<(int Cell, double Mean, double Cv)> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        var stable = cells.Where(c => c.Mean is >= 30 and <= 230 && c.Cv < 0.03).OrderByDescending(c => c.Mean).ToList();
        if (stable.Count > 0)
        {
            return stable[0].Cell;
        }

        var unclipped = cells.Where(c => c.Mean <= 230).OrderByDescending(c => c.Mean).ToList();
        return unclipped.Count > 0 ? unclipped[0].Cell : cells.OrderByDescending(c => c.Mean).First().Cell;
    }
}

public static class DarkLookAnalysis
{
    public static DarkLook Measure(Mat a, Mat b, double exposure, double gain)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        using var ga = Gray(a);
        using var gb = Gray(b);

        // Dark = the local average is low, so lamps, screens and their glow are excluded.
        using var blurred = new Mat();
        Cv2.Blur(ga, blurred, new Size(31, 31));
        using var dark = new Mat();
        Cv2.Threshold(blurred, dark, 40, 255, ThresholdTypes.BinaryInv);
        var darkCount = Cv2.CountNonZero(dark);
        var fraction = darkCount / (double)ga.Total();
        if (darkCount < 1000)
        {
            return new DarkLook { Exposure = exposure, Gain = gain, DarkPixelFraction = fraction, Notes = "Too few dark pixels to measure." };
        }

        var darkMean = Cv2.Mean(ga, dark)[0];
        using var fa = new Mat();
        using var fb = new Mat();
        ga.ConvertTo(fa, MatType.CV_32F);
        gb.ConvertTo(fb, MatType.CV_32F);
        using var diff = new Mat();
        Cv2.Subtract(fa, fb, diff);
        Cv2.MeanStdDev(diff, out _, out var sd, dark);
        var temporal = sd[0] / Math.Sqrt(2);

        var hot = HotMask(ga);
        using var hotB = HotMask(gb);
        Cv2.BitwiseAnd(hot, hotB, hot);
        Cv2.BitwiseAnd(hot, dark, hot);
        var hotCount = Cv2.CountNonZero(hot);
        hot.Dispose();

        return new DarkLook
        {
            Exposure = exposure,
            Gain = gain,
            DarkPixelFraction = Math.Round(fraction, 4),
            DarkMean = Math.Round(darkMean, 2),
            TemporalNoise = Math.Round(temporal, 3),
            HotPixelCandidates = hotCount,
            Notes = "Indoor scene, not a dark frame: a first look only. Repeat with the lens cap on (bench test).",
        };
    }

    private static Mat Gray(Mat m)
    {
        var g = new Mat();
        if (m.Channels() == 3)
        {
            Cv2.CvtColor(m, g, ColorConversionCodes.BGR2GRAY);
        }
        else
        {
            m.CopyTo(g);
        }

        return g;
    }

    private static Mat HotMask(Mat gray)
    {
        using var median = new Mat();
        Cv2.MedianBlur(gray, median, 3);
        using var excess = new Mat();
        Cv2.Subtract(gray, median, excess);
        var mask = new Mat();
        Cv2.Threshold(excess, mask, 24, 255, ThresholdTypes.Binary);
        return mask;
    }
}
