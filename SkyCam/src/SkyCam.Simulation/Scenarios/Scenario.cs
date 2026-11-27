using System.Text.Json;
using System.Text.Json.Serialization;
using SkyCam.Core;
using SkyCam.Simulation.Astronomy;
using SkyCam.Simulation.Camera;
using SkyCam.Simulation.Objects;
using SkyCam.Simulation.Rendering;

namespace SkyCam.Simulation.Scenarios;

/// <summary>A value that changes through the night: linear between keyframes, constant beyond the ends.</summary>
/// <param name="Hours">Hours after the scenario start.</param>
/// <param name="Value">The value at that time.</param>
public readonly record struct Keyframe(double Hours, double Value)
{
    public static double Evaluate(IReadOnlyList<Keyframe>? keyframes, double hours, double fallback)
    {
        if (keyframes is null || keyframes.Count == 0)
        {
            return fallback;
        }

        if (hours <= keyframes[0].Hours)
        {
            return keyframes[0].Value;
        }

        for (var i = 1; i < keyframes.Count; i++)
        {
            var (h0, v0) = keyframes[i - 1];
            var (h1, v1) = keyframes[i];
            if (hours <= h1)
            {
                return h1 > h0 ? v0 + ((v1 - v0) * (hours - h0) / (h1 - h0)) : v1;
            }
        }

        return keyframes[^1].Value;
    }

    public static double Max(IReadOnlyList<Keyframe>? keyframes, double fallback) =>
        keyframes is null || keyframes.Count == 0 ? fallback : keyframes.Max(k => k.Value);
}

/// <summary>A meteor shower: a radiant, a peak and a rate.</summary>
public sealed record ShowerSpec
{
    public required string Name { get; init; }

    public required double RadiantRaDeg { get; init; }

    public required double RadiantDecDeg { get; init; }

    /// <summary>Zenithal hourly rate at the peak (meteors to magnitude +6.5 with the radiant overhead).</summary>
    public required double Zhr { get; init; }

    public required DateTimeOffset PeakUtc { get; init; }

    /// <summary>Full width at half maximum of the activity profile, in hours.</summary>
    public double FwhmHours { get; init; } = 24;

    /// <summary>Angular speed of a meteor 90° from the radiant, degrees per second.</summary>
    public double SpeedDegPerSec { get; init; } = 30;

    public double PopulationIndex { get; init; } = 2.6;
}

/// <summary>What meteors a scenario produces.</summary>
public sealed record MeteorScenario
{
    /// <summary>Sporadic meteors per hour (brighter than <see cref="MeteorSpec.FaintestMagnitude"/>), over the night.</summary>
    public IReadOnlyList<Keyframe>? SporadicPerHour { get; init; }

    public double FireballsPerHour { get; init; } = 0.02;

    public MeteorSpec Spec { get; init; } = new();

    public IReadOnlyList<ShowerSpec> Showers { get; init; } = [];

    /// <summary>Meteors on a regular beat, on top of the random ones; none when absent.</summary>
    public PeriodicMeteors? Periodic { get; init; }
}

/// <summary>
/// Meteors at a fixed interval (e.g. one every 30 s), for testing detection against a known, steady supply. Their
/// positions, directions, speeds and brightness are random (from <see cref="Spec"/>); only the timing is regular.
/// </summary>
public sealed record PeriodicMeteors
{
    /// <summary>Seconds between one meteor's start and the next.</summary>
    public required double IntervalSeconds { get; init; }

    /// <summary>Seconds after the run's start of the first meteor; half an interval when absent.</summary>
    public double? FirstAfterSeconds { get; init; }

    /// <summary>Each start moves by a random amount up to this many seconds either way (0 keeps the beat exact).</summary>
    public double JitterSeconds { get; init; }

    /// <summary>Brightness, speed and duration ranges; the scenario's meteor spec when absent.</summary>
    public MeteorSpec? Spec { get; init; }

    /// <summary>The ground-truth label, so these can be told apart from sporadic and shower meteors.</summary>
    public string Label { get; init; } = "periodic";

    /// <summary>Start times of the meteors from <paramref name="start"/> to <paramref name="end"/>, before jitter.</summary>
    public IEnumerable<DateTimeOffset> BeatTimes(DateTimeOffset start, DateTimeOffset end)
    {
        if (!(IntervalSeconds > 0))
        {
            throw new InvalidOperationException("meteors.periodic.intervalSeconds must be more than 0.");
        }

        var interval = TimeSpan.FromSeconds(IntervalSeconds);
        for (var t = start + TimeSpan.FromSeconds(FirstAfterSeconds ?? IntervalSeconds / 2); t < end; t += interval)
        {
            yield return t;
        }
    }
}

/// <summary>
/// An autonomous dusk-to-dawn timeline (plan §6.5): sky, meteors, showers, aircraft and satellites, plus the camera.
/// Saved and loaded as JSON; sample scenarios live in the repo's <c>scenarios</c> folder.
/// </summary>
/// <remarks>
/// Not yet simulated (deferred): the Moon, clouds, aurora, lightning, insects/birds, dew, headlights and camera
/// faults.
/// </remarks>
public sealed record Scenario
{
    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public required string Name { get; init; }

    public string? Description { get; init; }

    /// <summary>Seeds everything: star field, noise and the event timeline.</summary>
    public ulong Seed { get; init; } = 1;

    public SiteLocation Site { get; init; } = new();

    /// <summary>
    /// The evening of the night to simulate. Used when <see cref="StartUtc"/> / <see cref="EndUtc"/> are not
    /// given: the run goes from dusk to dawn, as defined by <see cref="DuskDawnSunAltitudeDeg"/>.
    /// </summary>
    public DateOnly? Night { get; init; }

    /// <summary>Sun altitude that marks dusk and dawn (−6° civil, −12° nautical).</summary>
    public double DuskDawnSunAltitudeDeg { get; init; } = -6;

    public DateTimeOffset? StartUtc { get; init; }

    public DateTimeOffset? EndUtc { get; init; }

    public SkyOptions Sky { get; init; } = new();

    /// <summary>Multiplier on the sky background over the night (e.g. a passing haze); 1 when absent.</summary>
    public IReadOnlyList<Keyframe>? SkyBrightness { get; init; }

    public StarFieldOptions Stars { get; init; } = new();

    public OpticsOptions Optics { get; init; } = new();

    public MeteorScenario Meteors { get; init; } = new();

    /// <summary>Aircraft per hour; 0 when absent.</summary>
    public IReadOnlyList<Keyframe>? AircraftPerHour { get; init; }

    /// <summary>Satellites per hour while sunlit; 0 when absent.</summary>
    public IReadOnlyList<Keyframe>? SatellitesPerHour { get; init; }

    /// <summary>Satellites are only seen while the Sun still lights them (an hour or two after dusk and before dawn).</summary>
    public bool SatellitesNeedSunlight { get; init; } = true;

    /// <summary>The emulated camera; the default webcam profile when absent.</summary>
    public CameraProfile? Camera { get; init; }

    /// <summary>Camera settings applied at the start (resolution, exposure, gain…).</summary>
    public CameraSettings? CameraSettings { get; init; }

    public static Scenario Load(string path) => Parse(File.ReadAllText(path));

    public static Scenario Parse(string json) =>
        JsonSerializer.Deserialize<Scenario>(json, JsonOptions) ?? throw new InvalidDataException("Empty scenario.");

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public void Save(string path) => File.WriteAllText(path, ToJson() + "\n");

    /// <summary>The run's start and end, working out dusk and dawn from <see cref="Night"/> when needed.</summary>
    public (DateTimeOffset Start, DateTimeOffset End) ResolveTimes()
    {
        var start = StartUtc;
        var end = EndUtc;
        if (start is null || end is null)
        {
            if (Night is not { } night)
            {
                throw new InvalidOperationException($"Scenario '{Name}' needs either startUtc and endUtc, or night.");
            }

            // Search from local noon (by longitude) on the night's date.
            var noon = new DateTimeOffset(night.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero) - TimeSpan.FromHours(Site.LongitudeDeg / 15);
            start ??= Astro.NextSunCrossing(noon, Site, DuskDawnSunAltitudeDeg, setting: true)
                ?? throw new InvalidOperationException("The Sun does not set that far on this night.");
            end ??= Astro.NextSunCrossing(start.Value, Site, DuskDawnSunAltitudeDeg, setting: false)
                ?? throw new InvalidOperationException("The Sun does not rise on this night.");
        }

        if (end <= start)
        {
            throw new InvalidOperationException($"Scenario '{Name}' ends before it starts.");
        }

        return (start.Value.ToUniversalTime(), end.Value.ToUniversalTime());
    }

    /// <summary>Scene options for this scenario (the sensor comes from the camera profile).</summary>
    public SceneOptions ToSceneOptions() => new()
    {
        Seed = Seed,
        Site = Site,
        Sky = Sky,
        Stars = Stars,
        Optics = Optics,
    };

    /// <summary>
    /// Builds an engine positioned at the scenario's start, with its camera set up and its timeline attached.
    /// </summary>
    public SimulationEngine CreateEngine()
    {
        var (start, end) = ResolveTimes();
        var engine = SimulationEngine.WithCamera(ToSceneOptions(), Camera ?? CameraProfile.DefaultWebcam, start);
        if (CameraSettings is { } settings && engine.Capture is EmulatedCamera camera)
        {
            camera.Apply(settings);
        }

        engine.AddDriver(new ScenarioDriver(this, start, end));
        return engine;
    }
}
