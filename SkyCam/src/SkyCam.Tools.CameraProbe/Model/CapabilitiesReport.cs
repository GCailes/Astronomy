using System.Text.Json;
using System.Text.Json.Serialization;
using SkyCam.Tools.CameraProbe.Devices;

namespace SkyCam.Tools.CameraProbe.Model;

/// <summary>The contents of camera-capabilities.json.</summary>
public sealed record CapabilitiesReport
{
    public string Tool { get; init; } = "SkyCam.Tools.CameraProbe";

    public string? ToolVersion { get; init; }

    public string? OpenCvVersion { get; init; }

    public DateTimeOffset StartedUtc { get; init; }

    public DateTimeOffset? FinishedUtc { get; init; }

    public bool Quick { get; init; }

    public string? SceneNotes { get; init; }

    public DeviceInfo Device { get; init; } = new();

    /// <summary>Formats the capture pin advertises through DirectShow (IAMStreamConfig).</summary>
    public IReadOnlyList<DirectShowFormat> AdvertisedFormats { get; init; } = [];

    /// <summary>Control ranges, defaults and initial values reported by the driver (DirectShow interfaces).</summary>
    public IReadOnlyList<DirectShowControl> DriverControls { get; init; } = [];

    public IReadOnlyList<BackendReport> Backends { get; init; } = [];

    /// <summary>Controls that could not be restored at exit, if any.</summary>
    public IReadOnlyList<string> RestoreFailures { get; init; } = [];

    public IReadOnlyList<string> Notes { get; init; } = [];
}

public sealed record DeviceInfo
{
    public string? Name { get; init; }

    public string? DevicePath { get; init; }

    public int? DShowIndex { get; init; }

    public int? MsmfIndex { get; init; }
}

public sealed record BackendReport
{
    public string Backend { get; init; } = "";

    public int DeviceIndex { get; init; }

    public bool Opened { get; init; }

    public string? Error { get; init; }

    public IReadOnlyList<ModeResult> Modes { get; init; } = [];

    public PassthroughResult? Passthrough { get; init; }

    public ControlTestSetup? ControlSetup { get; init; }

    public IReadOnlyList<ControlResult> Controls { get; init; } = [];

    public ExposureSweepResult? ExposureSweep { get; init; }

    public DarkLook? LongExposureLook { get; init; }

    public IReadOnlyList<string> SampleFiles { get; init; } = [];
}

public sealed record ModeResult
{
    public int RequestedWidth { get; init; }

    public int RequestedHeight { get; init; }

    public string RequestedFourCC { get; init; } = "";

    /// <summary>True if the device delivered frames at exactly the requested size.</summary>
    public bool Accepted { get; init; }

    public int ActualWidth { get; init; }

    public int ActualHeight { get; init; }

    public string? ActualFourCC { get; init; }

    public double? ReportedFps { get; init; }

    /// <summary>Seconds from requesting the mode to the first frame (MSMF can take tens of seconds).</summary>
    public double? SwitchSeconds { get; init; }

    /// <summary>The mode this request snapped to, when it was measured already under another request.</summary>
    public string? SameAs { get; init; }

    public IntervalStats? Timing { get; init; }

    public double? MeanBrightness { get; init; }
}

/// <summary>Frame-interval statistics over a measurement window.</summary>
public sealed record IntervalStats(
    int Frames,
    int FailedReads,
    double Seconds,
    double MeasuredFps,
    double MeanIntervalMs,
    double MedianIntervalMs,
    double StdDevIntervalMs,
    double MaxIntervalMs,
    int Gaps)
{
    /// <summary>Repeats of the previous frame that were not counted (MSMF re-delivers frames during long exposures).</summary>
    public int DuplicateFrames { get; init; }

    /// <summary>Builds the statistics from the times (in seconds) at which frames arrived.</summary>
    public static IntervalStats FromArrivals(IReadOnlyList<double> arrivalSeconds, int failedReads)
    {
        ArgumentNullException.ThrowIfNull(arrivalSeconds);
        if (arrivalSeconds.Count < 2)
        {
            return new IntervalStats(arrivalSeconds.Count, failedReads, 0, 0, 0, 0, 0, 0, 0);
        }

        var intervals = new double[arrivalSeconds.Count - 1];
        for (var i = 1; i < arrivalSeconds.Count; i++)
        {
            intervals[i - 1] = (arrivalSeconds[i] - arrivalSeconds[i - 1]) * 1000;
        }

        var span = arrivalSeconds[^1] - arrivalSeconds[0];
        var mean = intervals.Average();
        var sorted = intervals.Order().ToArray();
        var median = sorted.Length % 2 == 1
            ? sorted[sorted.Length / 2]
            : (sorted[(sorted.Length / 2) - 1] + sorted[sorted.Length / 2]) / 2;
        var sd = Math.Sqrt(intervals.Sum(x => (x - mean) * (x - mean)) / intervals.Length);
        var gaps = intervals.Count(x => x > 1.5 * median);
        return new IntervalStats(
            arrivalSeconds.Count,
            failedReads,
            Math.Round(span, 3),
            span > 0 ? Math.Round(intervals.Length / span, 2) : 0,
            Math.Round(mean, 2),
            Math.Round(median, 2),
            Math.Round(sd, 2),
            Math.Round(sorted[^1], 2),
            gaps);
    }
}

public sealed record PassthroughResult
{
    /// <summary>True if undecoded MJPEG (a JPEG per frame) could be read through OpenCV.</summary>
    public bool Works { get; init; }

    /// <summary>The property that enabled it, e.g. "CONVERT_RGB=0" or "FORMAT=-1".</summary>
    public string? Method { get; init; }

    public IReadOnlyList<string> Attempts { get; init; } = [];

    public IReadOnlyList<MjpegSize> FrameSizes { get; init; } = [];
}

public sealed record MjpegSize(int Width, int Height, int Frames, double MeanBytes, int MinBytes, int MaxBytes, double MeasuredFps);

public sealed record ControlTestSetup
{
    public int Width { get; init; }

    public int Height { get; init; }

    public string? FourCC { get; init; }

    public string? Description { get; init; }

    /// <summary>The region used for "bright region" brightness, as x, y, width, height.</summary>
    public int[]? BrightRegion { get; init; }

    public double BaselineMean { get; init; }

    public double BaselineRegionMean { get; init; }

    /// <summary>Frame-to-frame noise (flicker) of the whole-frame mean over the baseline frames.</summary>
    public double NoiseMean { get; init; }

    public double NoiseRegionMean { get; init; }
}

public sealed record ControlResult
{
    public string Name { get; init; } = "";

    public int PropertyId { get; init; }

    public double Initial { get; init; }

    public double? RangeMin { get; init; }

    public double? RangeMax { get; init; }

    public double? RangeStep { get; init; }

    public double? DriverDefault { get; init; }

    public string? Conditions { get; init; }

    public IReadOnlyList<ControlTrial> Trials { get; init; } = [];

    public bool ReadBackFollows { get; init; }

    public bool ImageChanges { get; init; }

    /// <summary>works, ignored, readback-only, unsupported, inconclusive or error.</summary>
    public string Verdict { get; init; } = "";

    public string? Notes { get; init; }
}

public sealed record ControlTrial
{
    public double Requested { get; init; }

    public bool SetReturned { get; init; }

    public double ReadBack { get; init; }

    public double Mean { get; init; }

    public double RegionMean { get; init; }

    public double StdDev { get; init; }

    public double Saturation { get; init; }

    public double BlueRed { get; init; }

    public double Sharpness { get; init; }

    public double DiffFromBaseline { get; init; }

    public double? FrameIntervalMs { get; init; }

    /// <summary>For auto controls: whether the driver reports its auto flag set afterwards (DirectShow read).</summary>
    public bool? DriverAuto { get; init; }

    public int? DriverValue { get; init; }

    public IReadOnlyList<string> Changed { get; init; } = [];
}

public sealed record ExposureSweepResult
{
    public int Width { get; init; }

    public int Height { get; init; }

    public string? FourCC { get; init; }

    public double Gain { get; init; }

    public IReadOnlyList<ExposureStep> Steps { get; init; } = [];

    public ExposureAnalysisResult? Analysis { get; init; }
}

public sealed record ExposureStep
{
    public double Requested { get; init; }

    public double ReadBack { get; init; }

    public IntervalStats? Timing { get; init; }

    public double Mean { get; init; }

    public double RegionMean { get; init; }

    public double SaturatedFraction { get; init; }
}

public sealed record ExposureAnalysisResult
{
    public string Units { get; init; } = "Unknown";

    public double? IntervalSlope { get; init; }

    public double? IntervalInterceptLog2Seconds { get; init; }

    public double? IntervalFitR2 { get; init; }

    public int IntervalLimitedSteps { get; init; }

    /// <summary>Steps used for the interval fit: the run that keeps doubling, up to the plateau.</summary>
    public int IntervalFitSteps { get; init; }

    public double? BrightnessSlope { get; init; }

    public int BrightnessSteps { get; init; }

    /// <summary>The fastest frame interval, i.e. the mode's own frame period, in ms.</summary>
    public double BaseIntervalMs { get; init; }

    /// <summary>The highest exposure value the driver accepted (read back as requested).</summary>
    public double? MaxAcceptedValue { get; init; }

    /// <summary>The frame interval at the highest accepted value, an upper bound on the real exposure.</summary>
    public double? MaxExposureSeconds { get; init; }

    /// <summary>Exposure value above which longer settings stop lengthening the frame interval, if any.</summary>
    public double? IntervalPlateauFrom { get; init; }

    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>A first look at temporal noise and hot pixels in the dark parts of a long exposure at high gain.</summary>
public sealed record DarkLook
{
    public double Exposure { get; init; }

    public double Gain { get; init; }

    public double DarkPixelFraction { get; init; }

    public double DarkMean { get; init; }

    /// <summary>σ of a single frame's temporal noise in dark pixels, from the difference of two frames / √2.</summary>
    public double TemporalNoise { get; init; }

    /// <summary>Isolated dark-region pixels at least 25 DN above their 3×3 median in both frames.</summary>
    public int HotPixelCandidates { get; init; }

    public string? Notes { get; init; }
}

public static class ReportJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize(CapabilitiesReport report) => JsonSerializer.Serialize(report, Options);

    public static CapabilitiesReport Deserialize(string json) =>
        JsonSerializer.Deserialize<CapabilitiesReport>(json, Options)
        ?? throw new JsonException("Empty capabilities report.");
}
