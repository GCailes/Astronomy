using SkyCam.Simulation.Astronomy;
using SkyCam.Simulation.Objects;
using SkyCam.Simulation.Rendering;

namespace SkyCam.Simulation.Scenarios;

/// <summary>
/// Plays a <see cref="Scenario"/>: the whole night's events are generated up front from the seed (so they do not
/// depend on frame rate or exposure), then added to the scene as simulated time reaches them.
/// </summary>
public sealed class ScenarioDriver : ISceneDriver
{
    private const ulong SporadicStream = 100;
    private const ulong FireballStream = 101;
    private const ulong AircraftStream = 102;
    private const ulong SatelliteStream = 103;
    private const ulong PeriodicStream = 104;
    private const ulong ShowerStream = 200;

    private readonly List<SimObject> _events;
    private int _next;

    public ScenarioDriver(Scenario scenario, DateTimeOffset startUtc, DateTimeOffset endUtc)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        Scenario = scenario;
        StartUtc = startUtc;
        EndUtc = endUtc;
        _events = Generate(scenario, startUtc, endUtc);
    }

    public Scenario Scenario { get; }

    public DateTimeOffset StartUtc { get; }

    public DateTimeOffset EndUtc { get; }

    /// <summary>Every event of the night, in start order (not yet added ones included).</summary>
    public IReadOnlyList<SimObject> Events => _events;

    /// <summary>Number of events added to the scene so far.</summary>
    public int AddedCount => _next;

    public void Advance(SimulationEngine engine, DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(engine);
        engine.Scene.SkyBrightnessFactor = Keyframe.Evaluate(Scenario.SkyBrightness, (from - StartUtc).TotalHours, 1.0);

        while (_next < _events.Count && _events[_next].StartUtc < to)
        {
            var obj = _events[_next++];
            if (obj.VisibleUntilUtc >= from)
            {
                engine.Inject(obj);
            }
        }
    }

    /// <summary>The shower rate per hour (of meteors as generated) at a moment.</summary>
    public static double ShowerRatePerHour(ShowerSpec shower, MeteorSpec spec, SiteLocation site, DateTimeOffset utc)
    {
        ArgumentNullException.ThrowIfNull(shower);
        ArgumentNullException.ThrowIfNull(spec);
        var radiant = RadiantDirection(shower, site, utc);
        if (radiant.Z <= 0)
        {
            return 0;
        }

        var sigma = shower.FwhmHours / 2.3548;
        var activity = Math.Exp(-0.5 * Math.Pow((utc - shower.PeakUtc).TotalHours / sigma, 2));

        // ZHR counts meteors to +6.5; we only generate those brighter than the spec's faint limit.
        var brightFraction = Math.Pow(shower.PopulationIndex, spec.FaintestMagnitude - 6.5);
        return shower.Zhr * activity * radiant.Z * brightFraction;
    }

    public static Vec3 RadiantDirection(ShowerSpec shower, SiteLocation site, DateTimeOffset utc)
    {
        ArgumentNullException.ThrowIfNull(shower);
        ArgumentNullException.ThrowIfNull(site);
        return Astro.EquatorialToHorizontal(shower.RadiantRaDeg, shower.RadiantDecDeg, Astro.LocalSiderealTimeDeg(utc, site.LongitudeDeg), site.LatitudeDeg);
    }

    private static List<SimObject> Generate(Scenario s, DateTimeOffset start, DateTimeOffset end)
    {
        var root = new SimRandom(s.Seed).Derive(7);
        var minAlt = 90 - (s.Optics.FieldOfViewDeg / 2);
        var events = new List<SimObject>();
        double Hours(DateTimeOffset t) => (t - start).TotalHours;

        // Sporadic meteors.
        var spec = s.Meteors.Spec;
        AddPoisson(events, root.Derive(SporadicStream), start, end,
            t => Keyframe.Evaluate(s.Meteors.SporadicPerHour, Hours(t), 0),
            Keyframe.Max(s.Meteors.SporadicPerHour, 0),
            (r, t) => SimObjectFactory.Meteor(r, t, spec));

        // Fireballs.
        AddPoisson(events, root.Derive(FireballStream), start, end,
            _ => s.Meteors.FireballsPerHour,
            s.Meteors.FireballsPerHour,
            (r, t) => SimObjectFactory.Fireball(r, t));

        // Meteors on a regular beat.
        if (s.Meteors.Periodic is { } periodic)
        {
            var random = root.Derive(PeriodicStream);
            var periodicSpec = periodic.Spec ?? spec;
            ulong index = 0;
            foreach (var beat in periodic.BeatTimes(start, end))
            {
                var r = random.Derive(1000 + index++);
                var t = beat + TimeSpan.FromSeconds(periodic.JitterSeconds > 0 ? r.Range(-periodic.JitterSeconds, periodic.JitterSeconds) : 0);
                if (t >= start && t < end)
                {
                    events.Add(SimObjectFactory.Meteor(r, t, periodicSpec, label: periodic.Label));
                }
            }
        }

        // Showers.
        for (var i = 0; i < s.Meteors.Showers.Count; i++)
        {
            var shower = s.Meteors.Showers[i];
            var showerSpec = spec with { PopulationIndex = shower.PopulationIndex };
            var maxRate = shower.Zhr * Math.Pow(shower.PopulationIndex, spec.FaintestMagnitude - 6.5);
            AddPoisson(events, root.Derive(ShowerStream + (ulong)i), start, end,
                t => ShowerRatePerHour(shower, spec, s.Site, t),
                maxRate,
                (r, t) => SimObjectFactory.Meteor(r, t, showerSpec, radiant: RadiantDirection(shower, s.Site, t), radiantSpeedDegPerSec: shower.SpeedDegPerSec, label: shower.Name));
        }

        // Aircraft.
        AddPoisson(events, root.Derive(AircraftStream), start, end,
            t => Keyframe.Evaluate(s.AircraftPerHour, Hours(t), 0),
            Keyframe.Max(s.AircraftPerHour, 0),
            (r, t) => SimObjectFactory.Aircraft(r, t, minAlt));

        // Satellites, only while sunlit.
        AddPoisson(events, root.Derive(SatelliteStream), start, end,
            t => Keyframe.Evaluate(s.SatellitesPerHour, Hours(t), 0) * (s.SatellitesNeedSunlight ? SunlitFraction(s.Site, t) : 1),
            Keyframe.Max(s.SatellitesPerHour, 0),
            (r, t) => SimObjectFactory.Satellite(r, t, minAlt));

        events.Sort((a, b) => a.StartUtc.CompareTo(b.StartUtc));
        return events;
    }

    /// <summary>Rough fraction of low-orbit satellites still in sunlight, from the Sun's depression.</summary>
    private static double SunlitFraction(SiteLocation site, DateTimeOffset utc)
    {
        var sunAlt = Astro.SunAltitudeDeg(utc, site);
        return Math.Clamp((sunAlt + 30) / 24, 0, 1);
    }

    /// <summary>
    /// A Poisson process with a time-varying rate, by thinning. Each event's object gets its own derived random
    /// stream, so one event's randomness does not shift the next.
    /// </summary>
    private static void AddPoisson(
        List<SimObject> events,
        SimRandom random,
        DateTimeOffset start,
        DateTimeOffset end,
        Func<DateTimeOffset, double> ratePerHour,
        double maxRatePerHour,
        Func<SimRandom, DateTimeOffset, SimObject> create)
    {
        if (maxRatePerHour <= 0)
        {
            return;
        }

        var t = start;
        ulong index = 0;
        while (true)
        {
            t += TimeSpan.FromHours(random.NextExponential(1 / maxRatePerHour));
            if (t >= end)
            {
                return;
            }

            if (random.NextDouble() * maxRatePerHour < ratePerHour(t))
            {
                events.Add(create(random.Derive(1000 + index++), t));
            }
        }
    }
}
