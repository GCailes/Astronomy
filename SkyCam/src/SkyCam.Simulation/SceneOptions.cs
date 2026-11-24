using SkyCam.Simulation.Astronomy;
using SkyCam.Simulation.Rendering;

namespace SkyCam.Simulation;

/// <summary>Sky background: darkness, light pollution and twilight.</summary>
public sealed record SkyOptions
{
    /// <summary>
    /// Sky brightness at the zenith on a dark (moonless, post-twilight) night, in magnitudes per square arcsecond,
    /// including light pollution. About 21.5 is a truly dark site, 19.5–20 suburban, 18 a town.
    /// </summary>
    public double ZenithMagnitude { get; init; } = 19.8;

    /// <summary>Extra brightness of the light-pollution dome at the horizon, as a multiple of the zenith level.</summary>
    public double HorizonGlow { get; init; } = 3.0;

    /// <summary>Azimuth (degrees from north through east) of the brightest light-pollution dome, e.g. the nearest town.</summary>
    public double GlowAzimuthDeg { get; init; } = 225;

    /// <summary>Simulate twilight from the Sun's position.</summary>
    public bool Twilight { get; init; } = true;

    /// <summary>Overall multiplier on the sky background (manual slider, scenario keyframes, later the Moon).</summary>
    public double BrightnessMultiplier { get; init; } = 1.0;
}

/// <summary>The random star field.</summary>
public sealed record StarFieldOptions
{
    /// <summary>Faintest star generated. Each magnitude fainter roughly triples the number of stars.</summary>
    public double LimitingMagnitude { get; init; } = 7.0;

    /// <summary>
    /// Scintillation (twinkling): relative brightness σ of a star at the zenith in a 10 ms exposure. It grows towards
    /// the horizon and averages down for longer exposures.
    /// </summary>
    public double Scintillation { get; init; } = 0.3;

    /// <summary>Atmospheric extinction in magnitudes per airmass.</summary>
    public double Extinction { get; init; } = 0.25;
}

/// <summary>The image sensor's noise and response, independent of the requested exposure and gain.</summary>
public sealed record SensorOptions
{
    /// <summary>
    /// Electrons per second collected from a magnitude 0 star, summed over the three colour channels' mean. This sets
    /// the overall sensitivity (lens aperture × quantum efficiency).
    /// </summary>
    public double ZeroPointElectronsPerSecond { get; init; } = 25000;

    public double ReadNoiseElectrons { get; init; } = 3.0;

    public double DarkCurrentElectronsPerSecond { get; init; } = 1.0;

    /// <summary>Output level for zero signal, in 8-bit digital numbers.</summary>
    public double BlackLevelDn { get; init; } = 6;

    /// <summary>Fraction of pixels that are hot.</summary>
    public double HotPixelFraction { get; init; } = 1e-4;

    /// <summary>Mean dark current of a hot pixel in electrons per second (individual pixels vary widely).</summary>
    public double HotPixelElectronsPerSecond { get; init; } = 300;

    /// <summary>Multiplier on read and shot noise (a manual "noise" slider). 1 = physical.</summary>
    public double NoiseMultiplier { get; init; } = 1.0;
}

/// <summary>Everything needed to build a <see cref="SkyScene"/>.</summary>
public sealed record SceneOptions
{
    /// <summary>Seeds the star field, hot pixels and per-frame noise. Same seed, same calls → identical frames.</summary>
    public ulong Seed { get; init; } = 1;

    public SiteLocation Site { get; init; } = new();

    public SkyOptions Sky { get; init; } = new();

    public StarFieldOptions Stars { get; init; } = new();

    public SensorOptions Sensor { get; init; } = new();

    public OpticsOptions Optics { get; init; } = new();
}

/// <summary>How one frame is captured: what a camera's exposure and gain settings turn into.</summary>
/// <param name="Width">Image width in pixels.</param>
/// <param name="Height">Image height in pixels.</param>
/// <param name="ExposureSeconds">Integration time.</param>
/// <param name="DnPerElectron">Conversion gain: 8-bit output levels per electron (rises with the gain setting).</param>
/// <param name="JpegQuality">1–100 to pass the frame through JPEG compression (like an MJPEG camera); 0 for none.</param>
public sealed record CaptureParameters(int Width, int Height, double ExposureSeconds, double DnPerElectron, int JpegQuality = 0)
{
    /// <summary>1920 × 1080, 0.5 s, moderate gain, no JPEG.</summary>
    public static CaptureParameters Default { get; } = new(1920, 1080, 0.5, 0.5);
}
