using SkyCam.Core;
using SkyCam.Simulation.Astronomy;
using SkyCam.Simulation.GroundTruth;
using SkyCam.Simulation.Rendering;

namespace SkyCam.Simulation.Objects;

/// <summary>Something injected into the sky: a meteor, an aircraft, a satellite…</summary>
public abstract class SimObject
{
    /// <summary>Assigned by the scene when the object is added.</summary>
    public string Id { get; internal set; } = string.Empty;

    /// <summary>One of <see cref="SimObjectTypes"/>.</summary>
    public required string Type { get; init; }

    public required DateTimeOffset StartUtc { get; init; }

    /// <summary>Where it came from, e.g. "sporadic", "Geminids", "manual".</summary>
    public string? Label { get; init; }

    public abstract double DurationSeconds { get; }

    public DateTimeOffset EndUtc => StartUtc + TimeSpan.FromSeconds(DurationSeconds);

    /// <summary>When the object stops contributing light (a train can outlast the meteor).</summary>
    public virtual DateTimeOffset VisibleUntilUtc => EndUtc;

    /// <summary>Adds the light collected during an exposure to the signal image.</summary>
    public abstract void Render(RenderContext ctx, DateTimeOffset exposureStartUtc, double exposureSeconds);

    /// <summary>Describes the object for the ground-truth log, with its pixel track through this projection.</summary>
    public abstract GroundTruthRecord ToGroundTruth(FisheyeProjection projection);
}

/// <summary>Settings for a meteor's persistent train: a fading glow left along the path.</summary>
/// <param name="Fraction">Train brightness per second as a fraction of the head's brightness when it passed.</param>
/// <param name="DecaySeconds">Exponential fade time constant.</param>
public sealed record TrainOptions(double Fraction, double DecaySeconds);

/// <summary>A point source moving along a great circle at constant angular speed.</summary>
public sealed class MovingObject : SimObject
{
    private const int MaxSamples = 20000;

    /// <summary>Pixels added around a track for its ground-truth <see cref="GroundTruthRecord.Bounds"/> (the glow and bloom).</summary>
    private const double BoundsMarginPixels = 10;

    /// <summary>Starting direction (unit vector, horizontal frame).</summary>
    public required Vec3 Start { get; init; }

    /// <summary>Unit tangent at <see cref="Start"/> giving the direction of motion.</summary>
    public required Vec3 Direction { get; init; }

    public required double AngularSpeedDegPerSec { get; init; }

    public required double Duration { get; init; }

    public required ILightCurve Light { get; init; }

    public Bgr Colour { get; init; } = Bgr.White;

    /// <summary>Spot size relative to a star's.</summary>
    public double PsfScale { get; init; } = 1.0;

    /// <summary>Fraction of the light spread into a wide halo (fireball blooming).</summary>
    public double BloomFraction { get; init; }

    public double BloomScale { get; init; } = 6.0;

    public TrainOptions? Train { get; init; }

    public Bgr TrainColour { get; init; } = new Bgr(0.85, 1.35, 0.8).Normalized();

    public override double DurationSeconds => Duration;

    public override DateTimeOffset VisibleUntilUtc =>
        Train is null ? EndUtc : EndUtc + TimeSpan.FromSeconds(6 * Train.DecaySeconds);

    public double PathLengthDeg => AngularSpeedDegPerSec * Duration;

    public Vec3 PositionAt(double t) => Start.Along(Direction, Astro.DegToRad(AngularSpeedDegPerSec * t));

    public override void Render(RenderContext ctx, DateTimeOffset exposureStartUtc, double exposureSeconds)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var projection = ctx.Projection;
        var a = (exposureStartUtc - StartUtc).TotalSeconds;
        var b = a + exposureSeconds;

        // Upper bound on image speed (an equidistant fisheye stretches tangential motion by up to ~1.5× near the edge).
        var pixelsPerSecond = Math.Max(1e-6, 1.6 * projection.PixelsPerRadian * Astro.DegToRad(AngularSpeedDegPerSec));
        var sigma = projection.PsfSigma * PsfScale;
        var zp = ctx.ZeroPointElectronsPerSecond;

        var ha = Math.Max(a, 0);
        var hb = Math.Min(b, Duration);
        if (hb > ha)
        {
            var span = hb - ha;
            var n = (int)Math.Clamp(Math.Ceiling(Math.Max(span * pixelsPerSecond / 0.5, span / Light.TimeResolution)), 1, MaxSamples);
            var dt = span / n;
            for (var k = 0; k < n; k++)
            {
                var t = ha + ((k + 0.5) * dt);
                var v = PositionAt(t);
                if (v.Z <= 0)
                {
                    continue;
                }

                projection.TryProject(v, out var x, out var y);
                var electrons = Light.FluxAt(t) * zp * ctx.Transmission(v) * dt;
                ctx.AddPoint(x, y, sigma, electrons * (1 - BloomFraction), Colour);
                if (BloomFraction > 0)
                {
                    ctx.AddPoint(x, y, sigma * BloomScale, electrons * BloomFraction, Colour);
                }
            }
        }

        if (Train is { } train)
        {
            RenderTrain(ctx, train, a, b, pixelsPerSecond, sigma * 1.5);
        }
    }

    public override GroundTruthRecord ToGroundTruth(FisheyeProjection projection)
    {
        ArgumentNullException.ThrowIfNull(projection);
        var step = Math.Clamp(Duration / 100, 0.01, 1.0);
        var track = new List<TrackPoint>();
        for (var t = 0.0; t <= Duration + 1e-9; t += step)
        {
            var v = PositionAt(t);
            if (v.Z > 0 && projection.TryProject(v, out var x, out var y))
            {
                track.Add(new TrackPoint(StartUtc + TimeSpan.FromSeconds(t), Math.Round(x, 1), Math.Round(y, 1)));
            }
        }

        var peakFlux = 0.0;
        for (var i = 0; i <= 2000; i++)
        {
            peakFlux = Math.Max(peakFlux, Light.FluxAt(Duration * i / 2000));
        }

        var end = PositionAt(Duration);
        var parameters = new Dictionary<string, double>
        {
            ["angularSpeedDegPerSec"] = Math.Round(AngularSpeedDegPerSec, 3),
            ["durationSeconds"] = Math.Round(Duration, 3),
            ["pathLengthDeg"] = Math.Round(PathLengthDeg, 2),
            ["startAltitudeDeg"] = Math.Round(Start.AltitudeDeg, 2),
            ["startAzimuthDeg"] = Math.Round(Start.AzimuthDeg, 2),
            ["endAltitudeDeg"] = Math.Round(end.AltitudeDeg, 2),
            ["endAzimuthDeg"] = Math.Round(end.AzimuthDeg, 2),
        };
        if (Train is { } train)
        {
            parameters["trainDecaySeconds"] = Math.Round(train.DecaySeconds, 3);
        }

        return new GroundTruthRecord(Id, Type, StartUtc, EndUtc, Math.Round(Rendering.RenderContext.MagnitudeFromFlux(peakFlux), 2), track)
        {
            Label = Label,
            Parameters = parameters,
            Bounds = PixelBox.Around(track, BoundsMarginPixels, projection.Width, projection.Height),
            ImageWidth = projection.Width,
            ImageHeight = projection.Height,
        };
    }

    private void RenderTrain(RenderContext ctx, TrainOptions train, double a, double b, double pixelsPerSecond, double sigma)
    {
        var tau = train.DecaySeconds;
        var from = Math.Max(0, a - (6 * tau));
        var to = Math.Min(b, Duration);
        if (to <= from)
        {
            return;
        }

        var span = to - from;
        var n = (int)Math.Clamp(Math.Ceiling(span * pixelsPerSecond / 0.75), 1, MaxSamples);
        var dTau = span / n;
        var zp = ctx.ZeroPointElectronsPerSecond;
        for (var k = 0; k < n; k++)
        {
            var passed = from + ((k + 0.5) * dTau);

            // Glow integrated over the part of the exposure after the head passed this point.
            var lit = Math.Max(a, passed);
            var integral = tau * (Math.Exp(-(lit - passed) / tau) - Math.Exp(-(b - passed) / tau));
            if (integral <= 0)
            {
                continue;
            }

            var v = PositionAt(passed);
            if (v.Z <= 0)
            {
                continue;
            }

            var electrons = train.Fraction * Light.FluxAt(passed) * zp * ctx.Transmission(v) * integral * dTau;
            ctx.Projection.TryProject(v, out var x, out var y);
            ctx.AddPoint(x, y, sigma, electrons, TrainColour);
        }
    }
}
