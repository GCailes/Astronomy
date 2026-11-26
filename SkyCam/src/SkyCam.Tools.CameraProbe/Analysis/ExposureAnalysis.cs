using SkyCam.Tools.CameraProbe.Model;

namespace SkyCam.Tools.CameraProbe.Analysis;

/// <summary>
/// Works out what the driver's exposure units are from a sweep: if the frame interval doubles per step once it is
/// longer than the mode's frame period, and value 0 gives ~1 s, the units are log2(seconds).
/// </summary>
public static class ExposureAnalysis
{
    /// <summary>Exposure in seconds for a DirectShow-style log2 value (0 → 1 s, −5 → 1/32 s).</summary>
    public static double Log2ToSeconds(double value) => Math.Pow(2, value);

    public static double SecondsToLog2(double seconds) => Math.Log2(seconds);

    public static ExposureAnalysisResult Analyse(IReadOnlyList<ExposureStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var notes = new List<string>();
        var timed = steps.Where(s => s.Timing is { Frames: >= 2, MeanIntervalMs: > 0 }).ToList();
        if (timed.Count == 0)
        {
            return new ExposureAnalysisResult { Notes = ["No step delivered enough frames to time."] };
        }

        var baseInterval = timed.Min(s => s.Timing!.MedianIntervalMs);

        // Steps where the exposure, not the mode, sets the frame rate.
        var limited = timed.Where(s => s.Timing!.MedianIntervalMs > 1.3 * baseInterval).ToList();
        var limitedFit = limited.Count >= 2
            ? Fit(limited.Select(s => (s.Requested, Math.Log2(s.Timing!.MedianIntervalMs / 1000))).ToList())
            : null;

        // Plateau: from the lowest value where a further +1 step no longer lengthens the interval by ≥20 %.
        double? plateau = null;
        var ordered = limited.OrderBy(s => s.Requested).ToList();
        for (var i = 1; i < ordered.Count; i++)
        {
            if (ordered[i].Timing!.MedianIntervalMs < 1.2 * ordered[i - 1].Timing!.MedianIntervalMs)
            {
                plateau = ordered[i - 1].Requested;
                break;
            }
        }

        // Brightness: unsaturated steps, mean comfortably above black and below white.
        var lit = steps.Where(s => s.SaturatedFraction < 0.02 && s.Mean is > 8 and < 200).ToList();
        var brightFit = lit.Count >= 3 ? Fit(lit.Select(s => (s.Requested, Math.Log2(s.Mean))).ToList()) : null;

        var accepted = steps.Where(s => Math.Abs(s.ReadBack - s.Requested) < 0.01).ToList();
        double? maxAccepted = accepted.Count > 0 ? accepted.Max(s => s.Requested) : null;
        var maxStep = maxAccepted is null ? null : timed.FirstOrDefault(s => s.Requested == maxAccepted);
        double? maxSeconds = maxStep?.Timing is { } t ? Math.Round(t.MedianIntervalMs / 1000, 3) : null;

        var units = "Unknown";
        if (limitedFit is { } f && Math.Abs(f.Slope - 1) < 0.15 && Math.Abs(f.Intercept) < 0.4)
        {
            units = "Log2Seconds";
        }
        else if (limitedFit is null && brightFit is { } b && Math.Abs(b.Slope - 1) < 0.25)
        {
            units = "Log2Seconds";
            notes.Add("Units inferred from brightness only (no exposure-limited frame intervals).");
        }

        if (limitedFit is { } lf && units == "Unknown")
        {
            notes.Add($"Frame interval scales as 2^({lf.Slope:0.00}·value {lf.Intercept:+0.00;-0.00}); not plain log2 seconds.");
        }

        if (plateau is not null)
        {
            notes.Add($"Frame interval stops growing above exposure {plateau}.");
        }

        return new ExposureAnalysisResult
        {
            Units = units,
            IntervalSlope = Round(limitedFit?.Slope),
            IntervalInterceptLog2Seconds = Round(limitedFit?.Intercept),
            IntervalFitR2 = Round(limitedFit?.R2),
            IntervalLimitedSteps = limited.Count,
            BrightnessSlope = Round(brightFit?.Slope),
            BrightnessSteps = lit.Count,
            BaseIntervalMs = Math.Round(baseInterval, 2),
            MaxAcceptedValue = maxAccepted,
            MaxExposureSeconds = maxSeconds,
            IntervalPlateauFrom = plateau,
            Notes = notes,
        };
    }

    public readonly record struct LineFit(double Slope, double Intercept, double R2);

    /// <summary>Ordinary least squares of y on x.</summary>
    public static LineFit? Fit(IReadOnlyList<(double X, double Y)> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count < 2)
        {
            return null;
        }

        var mx = points.Average(p => p.X);
        var my = points.Average(p => p.Y);
        var sxx = points.Sum(p => (p.X - mx) * (p.X - mx));
        if (sxx == 0)
        {
            return null;
        }

        var sxy = points.Sum(p => (p.X - mx) * (p.Y - my));
        var slope = sxy / sxx;
        var intercept = my - (slope * mx);
        var ssTot = points.Sum(p => (p.Y - my) * (p.Y - my));
        var ssRes = points.Sum(p => Math.Pow(p.Y - (intercept + (slope * p.X)), 2));
        return new LineFit(slope, intercept, ssTot == 0 ? 1 : 1 - (ssRes / ssTot));
    }

    private static double? Round(double? v) => v is null ? null : Math.Round(v.Value, 3);
}
