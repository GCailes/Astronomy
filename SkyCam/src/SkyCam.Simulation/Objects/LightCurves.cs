namespace SkyCam.Simulation.Objects;

/// <summary>How bright an object is over its lifetime, as flux relative to a magnitude 0 source.</summary>
public interface ILightCurve
{
    /// <summary>Relative flux at <paramref name="t"/> seconds after the object appears (0 outside its lifetime).</summary>
    double FluxAt(double t);

    /// <summary>The shortest time scale in the curve, in seconds, so rendering samples it finely enough.</summary>
    double TimeResolution { get; }
}

/// <summary>A brief brightening: at <paramref name="Position"/> (fraction of the lifetime), Gaussian
/// <paramref name="Width"/> (fraction of the lifetime), adding <paramref name="Amplitude"/> times the base curve.</summary>
public readonly record struct Flare(double Position, double Width, double Amplitude);

/// <summary>A meteor: rises to a peak, then fades faster, with optional flares (fragmentation).</summary>
public sealed class MeteorLightCurve : ILightCurve
{
    private readonly double _peakFlux;

    public MeteorLightCurve(double peakMagnitude, double durationSeconds, double peakFraction = 0.6, IReadOnlyList<Flare>? flares = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(durationSeconds);
        PeakMagnitude = peakMagnitude;
        DurationSeconds = durationSeconds;
        PeakFraction = Math.Clamp(peakFraction, 0.05, 0.95);
        Flares = flares ?? [];
        _peakFlux = Math.Pow(10, -0.4 * peakMagnitude);
        var shortest = Flares.Count == 0 ? 0.02 : Flares.Min(f => f.Width);
        TimeResolution = Math.Max(0.0005, durationSeconds * Math.Min(0.02, shortest / 3));
    }

    /// <summary>Magnitude of the smooth curve's peak, before flares.</summary>
    public double PeakMagnitude { get; }

    public double DurationSeconds { get; }

    public double PeakFraction { get; }

    public IReadOnlyList<Flare> Flares { get; }

    public double TimeResolution { get; }

    public double FluxAt(double t)
    {
        var u = t / DurationSeconds;
        if (u is < 0 or > 1)
        {
            return 0;
        }

        var p = PeakFraction;
        var shape = u < p ? Math.Pow(u / p, 2) : Math.Pow((1 - u) / (1 - p), 1.5);
        var boost = 1.0;
        foreach (var flare in Flares)
        {
            var z = (u - flare.Position) / flare.Width;
            boost += flare.Amplitude * Math.Exp(-z * z);
        }

        return _peakFlux * shape * boost;
    }
}

/// <summary>Constant brightness, optionally with one flare (e.g. a satellite's solar panel glint).</summary>
public sealed class SteadyLightCurve : ILightCurve
{
    private readonly double _flux;

    public SteadyLightCurve(double magnitude, double durationSeconds, double? flareAtSeconds = null, double flareWidthSeconds = 2, double flareDeltaMagnitude = -3)
    {
        Magnitude = magnitude;
        DurationSeconds = durationSeconds;
        FlareAtSeconds = flareAtSeconds;
        FlareWidthSeconds = flareWidthSeconds;
        FlareDeltaMagnitude = flareDeltaMagnitude;
        _flux = Math.Pow(10, -0.4 * magnitude);
        TimeResolution = flareAtSeconds is null ? 1.0 : flareWidthSeconds / 5;
    }

    public double Magnitude { get; }

    public double DurationSeconds { get; }

    public double? FlareAtSeconds { get; }

    public double FlareWidthSeconds { get; }

    public double FlareDeltaMagnitude { get; }

    public double TimeResolution { get; }

    public double FluxAt(double t)
    {
        if (t < 0 || t > DurationSeconds)
        {
            return 0;
        }

        if (FlareAtSeconds is not { } at)
        {
            return _flux;
        }

        var z = (t - at) / FlareWidthSeconds;
        return _flux * (1 + ((Math.Pow(10, -0.4 * FlareDeltaMagnitude) - 1) * Math.Exp(-z * z)));
    }
}

/// <summary>Aircraft: steady navigation lights plus a periodic white strobe.</summary>
public sealed class AircraftLightCurve : ILightCurve
{
    private readonly double _steady;
    private readonly double _strobe;

    public AircraftLightCurve(double steadyMagnitude, double strobeMagnitude, double periodSeconds, double flashSeconds, double phaseSeconds, double durationSeconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(periodSeconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(flashSeconds);
        SteadyMagnitude = steadyMagnitude;
        StrobeMagnitude = strobeMagnitude;
        PeriodSeconds = periodSeconds;
        FlashSeconds = flashSeconds;
        PhaseSeconds = phaseSeconds;
        DurationSeconds = durationSeconds;
        _steady = Math.Pow(10, -0.4 * steadyMagnitude);
        _strobe = Math.Pow(10, -0.4 * strobeMagnitude);
        TimeResolution = flashSeconds / 4;
    }

    public double SteadyMagnitude { get; }

    public double StrobeMagnitude { get; }

    public double PeriodSeconds { get; }

    public double FlashSeconds { get; }

    public double PhaseSeconds { get; }

    public double DurationSeconds { get; }

    public double TimeResolution { get; }

    public bool IsStrobeOn(double t)
    {
        var phase = (t + PhaseSeconds) % PeriodSeconds;
        return phase < FlashSeconds;
    }

    public double FluxAt(double t)
    {
        if (t < 0 || t > DurationSeconds)
        {
            return 0;
        }

        return _steady + (IsStrobeOn(t) ? _strobe : 0);
    }
}
