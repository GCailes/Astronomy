using SkyCam.Simulation.Astronomy;
using SkyCam.Simulation.GroundTruth;
using SkyCam.Simulation.Rendering;

namespace SkyCam.Simulation.Objects;

/// <summary>Ranges for randomly generated meteors.</summary>
public sealed record MeteorSpec
{
    /// <summary>Brightest peak magnitude generated.</summary>
    public double BrightestMagnitude { get; init; } = -3;

    /// <summary>Faintest peak magnitude generated. Fainter meteors are invisible to a webcam anyway.</summary>
    public double FaintestMagnitude { get; init; } = 4;

    /// <summary>Ratio of meteor numbers between successive magnitudes (≈2.5 sporadic, ≈2.0–2.6 showers).</summary>
    public double PopulationIndex { get; init; } = 2.5;

    public double MinSpeedDegPerSec { get; init; } = 5;

    public double MaxSpeedDegPerSec { get; init; } = 45;

    public double MinDurationSeconds { get; init; } = 0.1;

    public double MaxDurationSeconds { get; init; } = 3.0;

    /// <summary>Longest path across the sky, in degrees; long-duration fast meteors are shortened to fit.</summary>
    public double MaxPathDeg { get; init; } = 70;

    /// <summary>Lowest altitude at which a random meteor starts.</summary>
    public double MinStartAltitudeDeg { get; init; } = 15;
}

/// <summary>Creates randomised scene objects. Every random choice comes from the <see cref="SimRandom"/> given.</summary>
public static class SimObjectFactory
{
    private static readonly Bgr[] MeteorColours =
    [
        new Bgr(1, 1, 1),
        new Bgr(0.85, 1.3, 0.85),
        new Bgr(0.7, 1.0, 1.3),
        new Bgr(1.2, 1.05, 0.75),
    ];

    /// <summary>A random direction above <paramref name="minAltitudeDeg"/>, uniform over the sky area.</summary>
    public static Vec3 RandomSkyPoint(SimRandom random, double minAltitudeDeg, double maxAltitudeDeg = 90)
    {
        ArgumentNullException.ThrowIfNull(random);
        var z = random.Range(Math.Sin(Astro.DegToRad(minAltitudeDeg)), Math.Sin(Astro.DegToRad(maxAltitudeDeg)));
        var az = random.Range(0, 2 * Math.PI);
        var h = Math.Sqrt(1 - (z * z));
        return new Vec3(h * Math.Sin(az), h * Math.Cos(az), z);
    }

    /// <summary>A random unit tangent at a point on the sphere.</summary>
    public static Vec3 RandomTangent(SimRandom random, Vec3 point)
    {
        ArgumentNullException.ThrowIfNull(random);
        var reference = Math.Abs(point.Z) < 0.9 ? new Vec3(0, 0, 1) : new Vec3(1, 0, 0);
        var e1 = reference.Cross(point).Normalized();
        var e2 = point.Cross(e1).Normalized();
        var phi = random.Range(0, 2 * Math.PI);
        return (e1 * Math.Cos(phi)) + (e2 * Math.Sin(phi));
    }

    /// <summary>Samples a magnitude from a power-law population: N(m) ∝ r^m between the two limits.</summary>
    public static double SampleMagnitude(SimRandom random, double brightest, double faintest, double populationIndex)
    {
        ArgumentNullException.ThrowIfNull(random);
        var r = populationIndex;
        var lo = Math.Pow(r, brightest);
        var hi = Math.Pow(r, faintest);
        return Math.Log(lo + (random.NextDouble() * (hi - lo))) / Math.Log(r);
    }

    /// <summary>
    /// A meteor. With a <paramref name="radiant"/> it moves directly away from it, at a speed that grows with
    /// distance from the radiant; otherwise its direction and speed are random.
    /// </summary>
    public static MovingObject Meteor(
        SimRandom random,
        DateTimeOffset startUtc,
        MeteorSpec spec,
        Vec3? startPoint = null,
        Vec3? radiant = null,
        double? radiantSpeedDegPerSec = null,
        double? peakMagnitude = null,
        string label = "sporadic")
    {
        ArgumentNullException.ThrowIfNull(random);
        ArgumentNullException.ThrowIfNull(spec);
        var start = startPoint ?? RandomSkyPoint(random, spec.MinStartAltitudeDeg);
        Vec3 direction;
        double speed;
        if (radiant is { } r && start.AngleTo(r) > Astro.DegToRad(2))
        {
            direction = start.TangentTowards(r) * -1;
            var maxSpeed = radiantSpeedDegPerSec ?? spec.MaxSpeedDegPerSec;
            speed = maxSpeed * Math.Sin(start.AngleTo(r)) * random.Range(0.85, 1.15);
        }
        else
        {
            direction = RandomTangent(random, start);
            speed = random.Range(spec.MinSpeedDegPerSec, spec.MaxSpeedDegPerSec);
        }

        speed = Math.Max(2, speed);

        // Log-uniform duration, then shortened so the path stays plausible.
        var duration = Math.Exp(random.Range(Math.Log(spec.MinDurationSeconds), Math.Log(spec.MaxDurationSeconds)));
        duration = Math.Clamp(Math.Min(duration, spec.MaxPathDeg / speed), spec.MinDurationSeconds, spec.MaxDurationSeconds);

        var magnitude = peakMagnitude ?? SampleMagnitude(random, spec.BrightestMagnitude, spec.FaintestMagnitude, spec.PopulationIndex);
        var flareCount = random.NextDouble() switch { < 0.6 => 0, < 0.9 => 1, _ => 2 };
        var flares = new Flare[flareCount];
        for (var i = 0; i < flareCount; i++)
        {
            flares[i] = new Flare(random.Range(0.3, 0.95), random.Range(0.02, 0.06), random.Range(0.5, 2.5));
        }

        TrainOptions? train = null;
        if (magnitude < 0)
        {
            train = new TrainOptions(random.Range(0.05, 0.15), random.Range(0.15, 0.6));
        }
        else if (magnitude < 2 && random.Chance(0.3))
        {
            train = new TrainOptions(0.03, random.Range(0.1, 0.3));
        }

        return new MovingObject
        {
            Type = SimObjectTypes.Meteor,
            StartUtc = startUtc,
            Label = label,
            Start = start,
            Direction = direction,
            AngularSpeedDegPerSec = speed,
            Duration = duration,
            Light = new MeteorLightCurve(magnitude, duration, random.Range(0.4, 0.8), flares),
            Colour = MeteorColours[random.Next(0, MeteorColours.Length)].Normalized(),
            Train = train,
        };
    }

    /// <summary>A fireball: a very bright, long meteor that fragments (flares) and blooms.</summary>
    public static MovingObject Fireball(SimRandom random, DateTimeOffset startUtc, Vec3? startPoint = null, double? peakMagnitude = null, string label = "sporadic")
    {
        ArgumentNullException.ThrowIfNull(random);
        var start = startPoint ?? RandomSkyPoint(random, 20);
        var speed = random.Range(8, 25);
        var duration = random.Range(1.5, 3.0);
        var magnitude = peakMagnitude ?? random.Range(-8, -4);
        var flares = new Flare[random.Next(2, 5)];
        for (var i = 0; i < flares.Length; i++)
        {
            flares[i] = new Flare(random.Range(0.35, 0.95), random.Range(0.015, 0.05), random.Range(1, 4));
        }

        return new MovingObject
        {
            Type = SimObjectTypes.Fireball,
            StartUtc = startUtc,
            Label = label,
            Start = start,
            Direction = RandomTangent(random, start),
            AngularSpeedDegPerSec = speed,
            Duration = duration,
            Light = new MeteorLightCurve(magnitude, duration, random.Range(0.5, 0.85), flares),
            Colour = MeteorColours[random.Next(0, MeteorColours.Length)].Normalized(),
            PsfScale = 1.4,
            BloomFraction = 0.15,
            Train = new TrainOptions(random.Range(0.1, 0.2), random.Range(0.6, 1.5)),
        };
    }

    /// <summary>
    /// An aircraft crossing the sky slowly from near the horizon, with steady navigation lights and a blinking
    /// strobe. With no <paramref name="startPoint"/> it enters at the edge of the field.
    /// </summary>
    public static MovingObject Aircraft(SimRandom random, DateTimeOffset startUtc, double minAltitudeDeg = 5, Vec3? startPoint = null, string label = "aircraft")
    {
        ArgumentNullException.ThrowIfNull(random);
        var start = startPoint ?? Vec3.FromAltAz(minAltitudeDeg + 1, random.Range(0, 360));
        var target = RandomSkyPoint(random, 25, 75);
        var direction = startPoint is null ? start.TangentTowards(target) : RandomTangent(random, start);
        var speed = random.Range(0.4, 1.5);
        var duration = TimeUntilBelow(start, direction, speed, minAltitudeDeg, 900);
        var period = random.Range(1.0, 1.5);
        return new MovingObject
        {
            Type = SimObjectTypes.Aircraft,
            StartUtc = startUtc,
            Label = label,
            Start = start,
            Direction = direction,
            AngularSpeedDegPerSec = speed,
            Duration = duration,
            Light = new AircraftLightCurve(random.Range(1.0, 3.0), random.Range(-1.5, 0.5), period, 0.08, random.Range(0, period), duration),
            Colour = new Bgr(0.85, 0.95, 1.2).Normalized(),
            PsfScale = 1.2,
        };
    }

    /// <summary>A satellite: slow and steady, occasionally flaring.</summary>
    public static MovingObject Satellite(SimRandom random, DateTimeOffset startUtc, double minAltitudeDeg = 5, Vec3? startPoint = null, string label = "satellite")
    {
        ArgumentNullException.ThrowIfNull(random);
        var start = startPoint ?? RandomSkyPoint(random, 20, 60);
        var direction = RandomTangent(random, start);
        var speed = random.Range(0.5, 1.5);
        var duration = TimeUntilBelow(start, direction, speed, minAltitudeDeg, Math.Min(240, random.Range(40, 120) / speed));
        double? flareAt = random.Chance(0.1) ? random.Range(0.2, 0.8) * duration : null;
        return new MovingObject
        {
            Type = SimObjectTypes.Satellite,
            StartUtc = startUtc,
            Label = label,
            Start = start,
            Direction = direction,
            AngularSpeedDegPerSec = speed,
            Duration = duration,
            Light = new SteadyLightCurve(random.Range(2.0, 5.0), duration, flareAt, random.Range(1, 3), random.Range(-5, -3)),
            Colour = Bgr.White,
        };
    }

    /// <summary>Seconds until a path drops below an altitude (after any initial climb), capped.</summary>
    private static double TimeUntilBelow(Vec3 start, Vec3 direction, double speedDegPerSec, double minAltitudeDeg, double maxSeconds)
    {
        var step = 1.0;
        for (var t = step; t < maxSeconds; t += step)
        {
            var v = start.Along(direction, Astro.DegToRad(speedDegPerSec * t));
            if (v.AltitudeDeg < minAltitudeDeg && t > 5)
            {
                return t;
            }
        }

        return maxSeconds;
    }
}
