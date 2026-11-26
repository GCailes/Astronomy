namespace SkyCam.Tools.CameraProbe.Analysis;

/// <summary>
/// Decides whether a measured value moved beyond frame-to-frame noise (flicker from displays, sensor noise).
/// </summary>
public static class ChangeDetector
{
    /// <summary>How many noise σ a change must exceed.</summary>
    public const double NoiseFactor = 4;

    /// <summary>Frame-to-frame spread (population σ) of a metric over the baseline frames.</summary>
    public static double Noise(IReadOnlyList<double> baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        if (baseline.Count < 2)
        {
            return 0;
        }

        var mean = baseline.Average();
        return Math.Sqrt(baseline.Sum(x => (x - mean) * (x - mean)) / baseline.Count);
    }

    /// <summary>The smallest change counted as real: k·noise, but never below an absolute or relative floor.</summary>
    public static double Threshold(double baselineMean, double noise, double absoluteFloor, double relativeFloor) =>
        Math.Max(NoiseFactor * noise, Math.Max(absoluteFloor, relativeFloor * Math.Abs(baselineMean)));

    public static bool IsChange(double value, double baselineMean, double noise, double absoluteFloor, double relativeFloor) =>
        Math.Abs(value - baselineMean) > Threshold(baselineMean, noise, absoluteFloor, relativeFloor);

    /// <summary>The verdict for a control from whether it reads back and whether any trial changed the image.</summary>
    public static string Verdict(bool supported, bool readBackFollows, bool imageChanges, bool visibleInScene)
    {
        if (!supported)
        {
            return "unsupported";
        }

        if (imageChanges)
        {
            return "works";
        }

        if (!visibleInScene)
        {
            return "inconclusive";
        }

        return readBackFollows ? "readback-only" : "ignored";
    }
}
