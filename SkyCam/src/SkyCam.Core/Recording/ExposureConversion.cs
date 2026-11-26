namespace SkyCam.Core.Recording;

/// <summary>Converts driver exposure values to seconds.</summary>
public static class ExposureConversion
{
    /// <summary>
    /// The 4K fisheye's measured offset (Phase 3): seconds ≈ 2^(value − 1.12), so 0 ≈ 0.46 s, −1 ≈ 0.23 s.
    /// </summary>
    public const double WebcamLog2Offset = -1.12;

    /// <summary>
    /// Seconds = 2^(value + <paramref name="offset"/>) for manual exposure; null when the exposure is unknown or on
    /// auto (the driver doesn't report the time auto exposure is using).
    /// </summary>
    public static Func<CameraSettings, double?> Log2(double offset) =>
        s => s.AutoExposure != true && s.Exposure is { } e ? Math.Pow(2, e + offset) : null;
}
