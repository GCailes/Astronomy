using SkyCam.Tools.CameraProbe.Analysis;
using SkyCam.Tools.CameraProbe.Model;

namespace SkyCam.Tools.CameraProbe.Tests;

public class ExposureAnalysisTests
{
    [Theory]
    [InlineData(0, 1.0)]
    [InlineData(-1, 0.5)]
    [InlineData(-5, 1.0 / 32)]
    [InlineData(-13, 1.0 / 8192)]
    public void Log2_values_convert_to_seconds(double value, double seconds)
    {
        Assert.Equal(seconds, ExposureAnalysis.Log2ToSeconds(value), 9);
        Assert.Equal(value, ExposureAnalysis.SecondsToLog2(seconds), 9);
    }

    [Fact]
    public void Doubling_intervals_with_one_second_at_zero_are_log2_seconds()
    {
        // A 30 fps mode: short exposures run at 33 ms, long ones at their exposure time.
        var steps = Enumerable.Range(-13, 14).Select(v => Step(v, Math.Max(33.3, 1000 * Math.Pow(2, v)), mean: 2 + (200 * Math.Pow(2, v)))).ToList();

        var result = ExposureAnalysis.Analyse(steps);

        Assert.Equal("Log2Seconds", result.Units);
        Assert.Equal(1.0, result.IntervalSlope!.Value, 2);
        Assert.Equal(0.0, result.IntervalInterceptLog2Seconds!.Value, 2);
        Assert.Equal(33.3, result.BaseIntervalMs, 1);
        Assert.Equal(0, result.MaxAcceptedValue);
        Assert.Equal(1.0, result.MaxExposureSeconds!.Value, 3);
        Assert.Equal(5, result.IntervalLimitedSteps); // -4 (62.5 ms) to 0
        Assert.Equal(5, result.IntervalFitSteps);
    }

    [Fact]
    public void The_measured_fisheye_is_log2_with_an_offset_and_a_047_second_ceiling()
    {
        // Unique-frame intervals measured on the 4K fisheye under MSMF (read-back stuck at -6), 26 Nov 2026.
        (double V, double Ms, double Mean)[] measured =
        [
            (-13, 32.1, 2.7), (-10, 32.3, 3.4), (-7, 32.1, 9.0), (-5, 32.2, 20.7), (-4, 46.1, 35.1), (-3, 48.1, 41.3),
            (-2, 96.7, 66.4), (-1, 205.0, 104.9), (0, 465.6, 159.6), (1, 469.5, 159.7), (2, 469.8, 160.4),
        ];
        var steps = measured.Select(m => Step(m.V, m.Ms, m.Mean) with { ReadBack = -6 }).ToList();

        var result = ExposureAnalysis.Analyse(steps);

        Assert.Equal("Log2SecondsOffset", result.Units);
        Assert.Equal(0, result.IntervalPlateauFrom);
        Assert.Null(result.MaxAcceptedValue);
        Assert.Equal(0.466, result.MaxExposureSeconds!.Value, 3);
        Assert.InRange(result.IntervalSlope!.Value, 0.9, 1.2);
        Assert.InRange(result.IntervalInterceptLog2Seconds!.Value, -1.3, -0.9);
        Assert.Contains(result.Notes, n => n.Contains("Read-back", StringComparison.Ordinal));
    }

    [Fact]
    public void A_driver_that_clamps_long_exposures_shows_a_plateau_and_its_real_maximum()
    {
        // Exposure stops lengthening above -2 (250 ms); values up to 0 are still accepted.
        var steps = Enumerable.Range(-8, 9).Select(v => Step(v, Math.Max(33.3, 1000 * Math.Pow(2, Math.Min(v, -2))))).ToList();

        var result = ExposureAnalysis.Analyse(steps);

        Assert.Equal(-2, result.IntervalPlateauFrom);
        Assert.Equal(0.25, result.MaxExposureSeconds!.Value, 3);
    }

    [Fact]
    public void Values_that_read_back_differently_are_not_counted_as_accepted()
    {
        var steps = new[]
        {
            Step(-1, 500),
            Step(0, 1000),
            Step(1, 1000) with { ReadBack = 0 },
        };

        Assert.Equal(0, ExposureAnalysis.Analyse(steps).MaxAcceptedValue);
    }

    [Fact]
    public void Without_exposure_limited_intervals_units_come_from_brightness()
    {
        // A slow mode (1 fps) hides the exposure time; brightness still doubles per step.
        var steps = Enumerable.Range(-10, 6).Select(v => Step(v, 1000, mean: 4000 * Math.Pow(2, v))).ToList();

        var result = ExposureAnalysis.Analyse(steps);

        Assert.Equal("Log2Seconds", result.Units);
        Assert.Equal(1.0, result.BrightnessSlope!.Value, 2);
        Assert.Contains(result.Notes, n => n.Contains("brightness", StringComparison.Ordinal));
    }

    [Fact]
    public void Linear_units_are_not_mistaken_for_log2()
    {
        // e.g. a driver taking exposure in 100 µs units: interval grows linearly, not exponentially, with value.
        var steps = new[] { 100, 200, 400, 800, 1600 }.Select(v => Step(v, Math.Max(33.3, v * 0.1 * 10))).ToList();

        Assert.Equal("Unknown", ExposureAnalysis.Analyse(steps).Units);
    }

    [Fact]
    public void Line_fit_recovers_slope_and_intercept()
    {
        var fit = ExposureAnalysis.Fit([(0, 1), (1, 3), (2, 5)]);

        Assert.NotNull(fit);
        Assert.Equal(2, fit.Value.Slope, 9);
        Assert.Equal(1, fit.Value.Intercept, 9);
        Assert.Equal(1, fit.Value.R2, 9);
        Assert.Null(ExposureAnalysis.Fit([(1, 1), (1, 2)]));
    }

    private static ExposureStep Step(double value, double intervalMs, double mean = 100) => new()
    {
        Requested = value,
        ReadBack = value,
        Mean = mean,
        Timing = new IntervalStats(10, 0, intervalMs * 9 / 1000, 1000 / intervalMs, intervalMs, intervalMs, 0.5, intervalMs, 0),
    };
}

public class IntervalStatsTests
{
    [Fact]
    public void Statistics_come_from_arrival_times()
    {
        var stats = IntervalStats.FromArrivals([0.0, 0.1, 0.2, 0.3, 0.6], failedReads: 2);

        Assert.Equal(5, stats.Frames);
        Assert.Equal(2, stats.FailedReads);
        Assert.Equal(0.6, stats.Seconds, 6);
        Assert.Equal(4 / 0.6, stats.MeasuredFps, 1);
        Assert.Equal(150, stats.MeanIntervalMs, 6);
        Assert.Equal(100, stats.MedianIntervalMs, 6);
        Assert.Equal(300, stats.MaxIntervalMs, 6);
        Assert.Equal(1, stats.Gaps);
    }

    [Fact]
    public void Too_few_frames_give_zeros()
    {
        var stats = IntervalStats.FromArrivals([1.0], 0);

        Assert.Equal(1, stats.Frames);
        Assert.Equal(0, stats.MeasuredFps);
    }
}

public class ChangeDetectorTests
{
    [Fact]
    public void Noise_is_the_spread_of_baseline_values()
    {
        Assert.Equal(1, ChangeDetector.Noise([9, 11, 9, 11]), 9);
        Assert.Equal(0, ChangeDetector.Noise([5]));
    }

    [Fact]
    public void A_change_must_beat_both_the_noise_and_the_floors()
    {
        // Noise 1 → 4 DN needed.
        Assert.False(ChangeDetector.IsChange(103.5, 100, noise: 1, absoluteFloor: 1, relativeFloor: 0.02));
        Assert.True(ChangeDetector.IsChange(104.5, 100, noise: 1, absoluteFloor: 1, relativeFloor: 0.02));

        // No noise: the relative floor (2 % of 100) applies.
        Assert.False(ChangeDetector.IsChange(101.5, 100, noise: 0, absoluteFloor: 1, relativeFloor: 0.02));
        Assert.True(ChangeDetector.IsChange(97.5, 100, noise: 0, absoluteFloor: 1, relativeFloor: 0.02));

        // Dark frame: the absolute floor applies.
        Assert.False(ChangeDetector.IsChange(2.5, 2, noise: 0.01, absoluteFloor: 1, relativeFloor: 0.02));
    }

    [Theory]
    [InlineData(false, false, false, true, "unsupported")]
    [InlineData(true, true, true, true, "works")]
    [InlineData(true, false, true, true, "works")]
    [InlineData(true, true, false, true, "readback-only")]
    [InlineData(true, false, false, true, "ignored")]
    [InlineData(true, true, false, false, "inconclusive")]
    public void Verdicts(bool supported, bool follows, bool changes, bool visible, string expected) =>
        Assert.Equal(expected, ChangeDetector.Verdict(supported, follows, changes, visible));
}

public class JpegBytesTests
{
    [Fact]
    public void Finds_the_end_of_a_padded_jpeg()
    {
        byte[] data = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 0xFF, 0xD9, 0, 0, 0, 0];

        Assert.Equal(9, JpegBytes.Length(data));
    }

    [Fact]
    public void Rejects_non_jpeg_data()
    {
        Assert.Equal(-1, JpegBytes.Length([0x10, 0x20, 0x30, 0x40]));
        Assert.Equal(-1, JpegBytes.Length([]));
    }

    [Fact]
    public void A_jpeg_without_an_end_marker_uses_the_whole_buffer()
    {
        Assert.Equal(5, JpegBytes.Length([0xFF, 0xD8, 0xFF, 1, 2]));
    }
}

public class BrightRegionTests
{
    [Fact]
    public void Prefers_the_brightest_stable_unclipped_cell()
    {
        var cells = new List<(int, double, double)>
        {
            (0, 255, 0.0),   // clipped lamp
            (1, 200, 0.10),  // flickering display
            (2, 150, 0.01),  // lit desk
            (3, 20, 0.0),    // dark
        };

        Assert.Equal(2, BrightRegion.SelectCell(cells));
    }

    [Fact]
    public void Falls_back_to_the_brightest_unclipped_cell()
    {
        var cells = new List<(int, double, double)> { (0, 255, 0), (1, 200, 0.2), (2, 10, 0) };

        Assert.Equal(1, BrightRegion.SelectCell(cells));
    }
}
