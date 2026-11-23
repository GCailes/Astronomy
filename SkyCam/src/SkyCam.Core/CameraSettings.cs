namespace SkyCam.Core;

/// <summary>
/// Camera settings, either as requested or as actually applied by the device.
/// A <c>null</c> property means "not requested" (when applying) or "unknown / not reported" (when read back).
/// </summary>
public sealed record CameraSettings
{
    public static CameraSettings Unknown { get; } = new();

    public int? Width { get; init; }

    public int? Height { get; init; }

    public double? FramesPerSecond { get; init; }

    /// <summary>Four-character pixel format code, e.g. "MJPG" or "YUY2".</summary>
    public string? FourCC { get; init; }

    public bool? AutoExposure { get; init; }

    /// <summary>
    /// Exposure in the driver's own units. Under DirectShow this is usually log2(seconds), e.g. 0 = 1 s, -5 = 1/32 s,
    /// but it varies by driver (see plan §6.1).
    /// </summary>
    public double? Exposure { get; init; }

    public double? Gain { get; init; }

    /// <summary>The capture backend in use, e.g. "DSHOW" or "MSMF", or a description for non-camera sources.</summary>
    public string? Backend { get; init; }

    public override string ToString()
    {
        var parts = new List<string>();
        if (Width is not null && Height is not null)
        {
            parts.Add($"{Width}x{Height}");
        }

        if (FourCC is not null)
        {
            parts.Add(FourCC);
        }

        if (FramesPerSecond is not null)
        {
            parts.Add($"{FramesPerSecond:0.##} fps");
        }

        if (AutoExposure is not null)
        {
            parts.Add(AutoExposure.Value ? "auto-exp" : "manual-exp");
        }

        if (Exposure is not null)
        {
            parts.Add($"exp {Exposure:0.###}");
        }

        if (Gain is not null)
        {
            parts.Add($"gain {Gain:0.###}");
        }

        if (Backend is not null)
        {
            parts.Add(Backend);
        }

        return parts.Count == 0 ? "(unknown)" : string.Join(", ", parts);
    }
}

/// <summary>A capture mode supported by a device.</summary>
public sealed record CameraMode(int Width, int Height, string? FourCC, double? FramesPerSecond);

/// <summary>The range of a numeric camera control, in the driver's units.</summary>
public readonly record struct ValueRange(double Min, double Max, double? Step = null);

/// <summary>What a frame source can do. Fields are <c>null</c> or empty when unknown.</summary>
public sealed record CameraCapabilities(
    IReadOnlyList<CameraMode> Modes,
    ValueRange? Exposure = null,
    ValueRange? Gain = null,
    bool SupportsControl = false)
{
    public static CameraCapabilities None { get; } = new([]);
}

/// <summary>Which OpenCV/Windows capture backend to use for a webcam.</summary>
public enum CaptureBackend
{
    Any,
    DShow,
    Msmf,
}
