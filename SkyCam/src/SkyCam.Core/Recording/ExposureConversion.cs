using System.Globalization;

namespace SkyCam.Core.Recording;

/// <summary>Converts driver exposure values to seconds.</summary>
public static class ExposureConversion
{
    /// <summary>
    /// The 4K fisheye's measured offset (Phase 3): seconds ≈ 2^(value − 1.12), so 0 ≈ 0.46 s, −1 ≈ 0.23 s.
    /// </summary>
    public const double WebcamLog2Offset = -1.12;

    /// <summary>The USB id of the 4K fisheye that <see cref="WebcamLog2Offset"/> was measured on.</summary>
    public const string MeasuredFisheyeUsbId = "VID_32E4 PID_0317";

    /// <summary>
    /// Seconds = 2^(value + <paramref name="offset"/>) for manual exposure; null when the exposure is unknown or on
    /// auto (the driver doesn't report the time auto exposure is using).
    /// </summary>
    public static Func<CameraSettings, double?> Log2(double offset) =>
        s => s.AutoExposure != true && s.Exposure is { } e ? Math.Pow(2, e + offset) : null;

    /// <summary>
    /// The offset for a camera: the measured one for the 4K fisheye, else 0 (DirectShow's nominal
    /// "value = log₂ seconds", which real drivers only roughly follow).
    /// </summary>
    public static double OffsetFor(string? usbId) =>
        string.Equals(usbId, MeasuredFisheyeUsbId, StringComparison.OrdinalIgnoreCase) ? WebcamLog2Offset : 0;

    /// <summary>Seconds for a driver step: 2^(step + offset).</summary>
    public static double Seconds(double step, double offset) => Math.Pow(2, step + offset);

    /// <summary>
    /// A shutter-speed style text: <c>0.47 s</c> or <c>2 s</c> for a quarter second or more, else <c>1/30 s</c>
    /// (the denominator rounded to a readable number).
    /// </summary>
    public static string FormatSeconds(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0)
        {
            return "?";
        }

        if (seconds >= 0.25)
        {
            return seconds >= 10
                ? string.Create(CultureInfo.InvariantCulture, $"{seconds:0} s")
                : string.Create(CultureInfo.InvariantCulture, $"{seconds:0.##} s");
        }

        var denominator = 1 / seconds;
        var rounded = denominator switch
        {
            < 20 => Math.Round(denominator),
            < 200 => Math.Round(denominator / 5) * 5,
            < 2000 => Math.Round(denominator / 50) * 50,
            _ => Math.Round(denominator / 500) * 500,
        };
        return string.Create(CultureInfo.InvariantCulture, $"1/{rounded:0} s");
    }
}
