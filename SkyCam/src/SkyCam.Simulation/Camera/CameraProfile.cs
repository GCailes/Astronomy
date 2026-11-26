using System.Text.Json;
using System.Text.Json.Serialization;
using SkyCam.Core;

namespace SkyCam.Simulation.Camera;

/// <summary>Units a camera driver uses for its exposure control.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ExposureUnits>))]
public enum ExposureUnits
{
    /// <summary>DirectShow style: log₂ of seconds (0 = 1 s, −5 = 1/32 s), shifted by <see cref="ExposureProfile.Log2Offset"/>.</summary>
    Log2Seconds,

    Seconds,

    Milliseconds,

    /// <summary>Units of 100 µs, as some Media Foundation and UVC drivers report.</summary>
    HundredMicroseconds,
}

/// <summary>One capture mode of an emulated camera.</summary>
public sealed record ProfileMode(int Width, int Height, string FourCC, double FramesPerSecond);

/// <summary>The exposure control's range and units.</summary>
public sealed record ExposureProfile
{
    public ExposureUnits Units { get; init; } = ExposureUnits.Log2Seconds;

    public double Min { get; init; } = -13;

    public double Max { get; init; }

    public double Step { get; init; } = 1;

    public double Default { get; init; } = -5;

    /// <summary>Hard limit on the real integration time, whatever the control says (the 4K fisheye: ~0.47 s, measured).</summary>
    public double MaxSeconds { get; init; } = 1.0;

    /// <summary>
    /// For <see cref="ExposureUnits.Log2Seconds"/>: added to the control value before taking 2^x. 0 is the textbook
    /// DirectShow mapping (0 = 1 s); the 4K fisheye measured about −1.1 (0 ≈ 0.46 s, −1 ≈ 0.2 s, −2 ≈ 0.1 s).
    /// </summary>
    public double Log2Offset { get; init; }

    /// <summary>Converts a control value to seconds (before the <see cref="MaxSeconds"/> limit).</summary>
    public double ToSeconds(double value) => Units switch
    {
        ExposureUnits.Log2Seconds => Math.Pow(2, value + Log2Offset),
        ExposureUnits.Seconds => value,
        ExposureUnits.Milliseconds => value / 1000,
        ExposureUnits.HundredMicroseconds => value / 10000,
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    /// <summary>Converts seconds to a control value.</summary>
    public double FromSeconds(double seconds) => Units switch
    {
        ExposureUnits.Log2Seconds => Math.Log2(seconds) - Log2Offset,
        ExposureUnits.Seconds => seconds,
        ExposureUnits.Milliseconds => seconds * 1000,
        ExposureUnits.HundredMicroseconds => seconds * 10000,
        _ => throw new ArgumentOutOfRangeException(nameof(seconds)),
    };
}

/// <summary>The gain control's range and what one unit does.</summary>
public sealed record GainProfile
{
    public double Min { get; init; }

    public double Max { get; init; } = 100;

    public double Step { get; init; } = 1;

    public double Default { get; init; } = 50;

    /// <summary>Decibels of amplification per control unit above <see cref="Min"/>.</summary>
    public double DbPerUnit { get; init; } = 0.24;
}

/// <summary>Driver behaviour that differs from the ideal (plan §6.7: "ignores exposure in MJPEG mode", …).</summary>
public sealed record CameraQuirks
{
    /// <summary>Manual exposure requests are ignored while the format is MJPEG (the camera stays on auto).</summary>
    public bool IgnoresExposureInMjpeg { get; init; }

    /// <summary>Exposure and gain snap to the control's step.</summary>
    public bool QuantisesControls { get; init; } = true;

    /// <summary>The frame rate drops so each frame can be exposed for the full exposure time.</summary>
    public bool FrameRateLimitedByExposure { get; init; } = true;

    /// <summary>The camera starts in auto-exposure.</summary>
    public bool StartsInAutoExposure { get; init; } = true;
}

/// <summary>
/// A camera's limits and noise (plan §6.7): modes, exposure and gain ranges, noise, JPEG quality and quirks.
/// Saved as JSON; fields listed in <see cref="ToBeMeasured"/> are estimates until characterisation (plan §7).
/// </summary>
public sealed record CameraProfile
{
    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public required string Name { get; init; }

    public string? Notes { get; init; }

    public required IReadOnlyList<ProfileMode> Modes { get; init; }

    /// <summary>Index into <see cref="Modes"/> used until a mode is requested.</summary>
    public int DefaultMode { get; init; }

    public ExposureProfile Exposure { get; init; } = new();

    public GainProfile Gain { get; init; } = new();

    /// <summary>Output levels (8-bit) per electron at minimum gain.</summary>
    public double DnPerElectronAtMinGain { get; init; } = 0.125;

    /// <summary>Electrons per second from a magnitude 0 star (lens aperture × quantum efficiency).</summary>
    public double ZeroPointElectronsPerSecond { get; init; } = 25000;

    public double ReadNoiseElectrons { get; init; } = 3.0;

    public double DarkCurrentElectronsPerSecond { get; init; } = 1.0;

    public double BlackLevelDn { get; init; } = 6;

    public double HotPixelFraction { get; init; } = 1e-4;

    public double HotPixelElectronsPerSecond { get; init; } = 300;

    /// <summary>JPEG quality of MJPEG output, 1–100.</summary>
    public int JpegQuality { get; init; } = 85;

    public CameraQuirks Quirks { get; init; } = new();

    /// <summary>Names of the fields above that are estimates, to be replaced with measured values.</summary>
    public IReadOnlyList<string> ToBeMeasured { get; init; } = [];

    /// <summary>
    /// The profile for the current 4K USB fisheye webcam, with estimated values (see <see cref="ToBeMeasured"/>).
    /// </summary>
    public static CameraProfile DefaultWebcam { get; } = LoadEmbedded("webcam-4k-fisheye.json");

    public static CameraProfile Load(string path) => Parse(File.ReadAllText(path));

    public static CameraProfile Parse(string json) =>
        JsonSerializer.Deserialize<CameraProfile>(json, JsonOptions) ?? throw new InvalidDataException("Empty camera profile.");

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public void Save(string path) => File.WriteAllText(path, ToJson() + "\n");

    /// <summary>The sensor part of the scene options, taken from this profile.</summary>
    public SensorOptions ToSensorOptions(double noiseMultiplier = 1.0) => new()
    {
        ZeroPointElectronsPerSecond = ZeroPointElectronsPerSecond,
        ReadNoiseElectrons = ReadNoiseElectrons,
        DarkCurrentElectronsPerSecond = DarkCurrentElectronsPerSecond,
        BlackLevelDn = BlackLevelDn,
        HotPixelFraction = HotPixelFraction,
        HotPixelElectronsPerSecond = HotPixelElectronsPerSecond,
        NoiseMultiplier = noiseMultiplier,
    };

    public CameraCapabilities ToCapabilities() => new(
        Modes.Select(m => new CameraMode(m.Width, m.Height, m.FourCC, m.FramesPerSecond)).ToList(),
        new ValueRange(Exposure.Min, Exposure.Max, Exposure.Step),
        new ValueRange(Gain.Min, Gain.Max, Gain.Step),
        SupportsControl: true);

    /// <summary>The largest frame any mode produces, in bytes as 8-bit BGR.</summary>
    public long MaxFrameBytes => Modes.Max(m => (long)m.Width * m.Height * 3);

    private static CameraProfile LoadEmbedded(string name)
    {
        var assembly = typeof(CameraProfile).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(n => n.EndsWith("." + name, StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }
}
