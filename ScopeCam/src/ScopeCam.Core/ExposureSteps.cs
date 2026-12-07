using System.Globalization;
using SkyCam.Core;
using SkyCam.Core.Recording;

namespace ScopeCam.Core;

/// <summary>An entry in an exposure drop-down: the driver's step and roughly how long it is.</summary>
public sealed record ExposureStep(double Value, string Label)
{
    public override string ToString() => Label;
}

public static class ExposureSteps
{
    /// <summary>
    /// The camera's exposure steps, longest first, labelled as times (<c>1/30 s  (step -5)</c>). DirectShow's
    /// nominal law (step = log₂ seconds) is used unless the camera's times were measured (the SkyCam fisheye), so
    /// for most cameras the times are approximate. Without a range from the driver, -13 to 0 is assumed.
    /// </summary>
    public static IReadOnlyList<ExposureStep> Build(ValueRange? range, string? usbId)
    {
        var offset = ExposureConversion.OffsetFor(usbId);
        var r = range ?? new ValueRange(-13, 0, 1);
        var step = r.Step is > 0 ? r.Step.Value : 1;
        var steps = new List<ExposureStep>();
        for (var v = r.Max; v >= r.Min - 1e-9 && steps.Count < 64; v -= step)
        {
            var value = Math.Round(v, 3);
            var time = ExposureConversion.FormatSeconds(ExposureConversion.Seconds(value, offset));
            steps.Add(new ExposureStep(value, string.Create(CultureInfo.InvariantCulture, $"{time}  (step {value:0.###})")));
        }

        return steps;
    }
}
