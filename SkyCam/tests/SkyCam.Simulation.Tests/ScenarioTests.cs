using SkyCam.Core;
using SkyCam.Simulation.Astronomy;
using SkyCam.Simulation.Camera;
using SkyCam.Simulation.GroundTruth;
using SkyCam.Simulation.Objects;
using SkyCam.Simulation.Scenarios;

namespace SkyCam.Simulation.Tests;

public class ScenarioTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SkyCam.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private static Scenario Busy(ulong seed = 5) => new()
    {
        Name = "busy",
        Seed = seed,
        StartUtc = Start,
        EndUtc = Start + TimeSpan.FromHours(2),
        Meteors = new MeteorScenario { SporadicPerHour = [new Keyframe(0, 300)], FireballsPerHour = 0 },
        AircraftPerHour = [new Keyframe(0, 10)],
        SatellitesPerHour = [new Keyframe(0, 20)],
        SatellitesNeedSunlight = false,
    };

    [Theory]
    [InlineData("geminids-2026-suburban.json")]
    [InlineData("test-burst-10min.json")]
    public void Sample_scenarios_load_and_round_trip(string file)
    {
        var scenario = Scenario.Load(Path.Combine(RepoRoot(), "scenarios", file));
        var (start, end) = scenario.ResolveTimes();
        Assert.True(end > start);
        Assert.NotNull(scenario.CameraSettings);

        var back = Scenario.Parse(scenario.ToJson());
        Assert.Equal(scenario.Name, back.Name);
        Assert.Equal(scenario.Seed, back.Seed);
        Assert.Equal(scenario.Meteors.Showers, back.Meteors.Showers);
        Assert.Equal(scenario.Sky, back.Sky);
        Assert.Equal(scenario.CameraSettings, back.CameraSettings);
        Assert.Equal(new ScenarioDriver(scenario, start, end).Events.Count, new ScenarioDriver(back, start, end).Events.Count);
    }

    [Fact]
    public void Night_resolves_to_dusk_and_dawn()
    {
        var scenario = new Scenario { Name = "night", Night = new DateOnly(2026, 12, 13) };
        var (start, end) = scenario.ResolveTimes();
        Assert.Equal(-6, Astro.SunAltitudeDeg(start, scenario.Site), 1);
        Assert.Equal(-6, Astro.SunAltitudeDeg(end, scenario.Site), 1);
        Assert.Equal(new DateOnly(2026, 12, 13), DateOnly.FromDateTime(start.UtcDateTime));
        Assert.Equal(new DateOnly(2026, 12, 14), DateOnly.FromDateTime(end.UtcDateTime));
        Assert.InRange((end - start).TotalHours, 14, 16.5); // midwinter at 52.5° N, civil dusk to dawn
    }

    [Fact]
    public void Same_seed_gives_the_same_timeline()
    {
        var a = new ScenarioDriver(Busy(5), Start, Start + TimeSpan.FromHours(2));
        var b = new ScenarioDriver(Busy(5), Start, Start + TimeSpan.FromHours(2));
        var c = new ScenarioDriver(Busy(6), Start, Start + TimeSpan.FromHours(2));
        Assert.Equal(a.Events.Select(e => (e.Type, e.StartUtc, e.DurationSeconds)), b.Events.Select(e => (e.Type, e.StartUtc, e.DurationSeconds)));
        Assert.NotEqual(a.Events.Select(e => e.StartUtc), c.Events.Select(e => e.StartUtc));
    }

    [Fact]
    public void Event_counts_follow_the_rates()
    {
        var driver = new ScenarioDriver(Busy(), Start, Start + TimeSpan.FromHours(2));
        var meteors = driver.Events.Count(e => e.Type == SimObjectTypes.Meteor);
        var aircraft = driver.Events.Count(e => e.Type == SimObjectTypes.Aircraft);
        var satellites = driver.Events.Count(e => e.Type == SimObjectTypes.Satellite);
        AssertPoisson(600, meteors);
        AssertPoisson(20, aircraft);
        AssertPoisson(40, satellites);
        Assert.True(driver.Events.Zip(driver.Events.Skip(1)).All(p => p.First.StartUtc <= p.Second.StartUtc));
    }

    [Fact]
    public void Rate_keyframes_shape_the_night()
    {
        var scenario = Busy() with { Meteors = new MeteorScenario { SporadicPerHour = [new Keyframe(0, 0), new Keyframe(1, 0), new Keyframe(1.0001, 400)], FireballsPerHour = 0 } };
        var driver = new ScenarioDriver(scenario, Start, Start + TimeSpan.FromHours(2));
        var meteors = driver.Events.Where(e => e.Type == SimObjectTypes.Meteor).ToList();
        Assert.All(meteors, m => Assert.True(m.StartUtc >= Start + TimeSpan.FromHours(1)));
        AssertPoisson(400, meteors.Count);
        Assert.Equal(2.5, Keyframe.Evaluate([new Keyframe(0, 0), new Keyframe(2, 5)], 1, 9));
        Assert.Equal(9, Keyframe.Evaluate(null, 1, 9));
    }

    [Fact]
    public void Shower_meteors_move_away_from_the_radiant()
    {
        var shower = new ShowerSpec { Name = "Test", RadiantRaDeg = 112, RadiantDecDeg = 33, Zhr = 2000, PeakUtc = Start, FwhmHours = 48 };
        var scenario = Busy() with { Meteors = new MeteorScenario { SporadicPerHour = [], FireballsPerHour = 0, Showers = [shower] }, AircraftPerHour = null, SatellitesPerHour = null };
        var driver = new ScenarioDriver(scenario, Start, Start + TimeSpan.FromHours(1));
        var meteors = driver.Events.Cast<MovingObject>().ToList();
        Assert.True(meteors.Count > 50);
        Assert.All(meteors, m =>
        {
            Assert.Equal("Test", m.Label);
            var radiant = ScenarioDriver.RadiantDirection(shower, scenario.Site, m.StartUtc);
            Assert.True(m.Direction.Dot(m.Start.TangentTowards(radiant)) < -0.99);
            Assert.True(m.PositionAt(m.Duration).AngleTo(radiant) > m.Start.AngleTo(radiant));
        });
    }

    [Fact]
    public void No_shower_meteors_while_the_radiant_is_below_the_horizon()
    {
        // The Geminid radiant is below the horizon in the late afternoon (UK).
        var shower = new ShowerSpec { Name = "GEM", RadiantRaDeg = 112, RadiantDecDeg = 33, Zhr = 150, PeakUtc = Start };
        var afternoon = new DateTimeOffset(2026, 12, 13, 13, 0, 0, TimeSpan.Zero);
        Assert.True(ScenarioDriver.RadiantDirection(shower, new SiteLocation(), afternoon).Z < 0);
        Assert.Equal(0, ScenarioDriver.ShowerRatePerHour(shower, new MeteorSpec(), new SiteLocation(), afternoon));
        Assert.True(ScenarioDriver.ShowerRatePerHour(shower, new MeteorSpec(), new SiteLocation(), Start + TimeSpan.FromHours(1)) > 5);
    }

    [Fact]
    public void Satellites_need_sunlight_by_default()
    {
        var midnight = Busy() with { SatellitesNeedSunlight = true, Meteors = new MeteorScenario(), AircraftPerHour = null };
        Assert.Empty(new ScenarioDriver(midnight, Start, Start + TimeSpan.FromHours(2)).Events);

        var dusk = new DateTimeOffset(2026, 12, 13, 17, 0, 0, TimeSpan.Zero);
        Assert.NotEmpty(new ScenarioDriver(midnight, dusk, dusk + TimeSpan.FromHours(1)).Events);
    }

    [Fact]
    public void Engine_adds_events_as_time_reaches_them()
    {
        var scenario = Busy() with
        {
            EndUtc = Start + TimeSpan.FromMinutes(2),
            Camera = CameraProfile.DefaultWebcam with { Modes = [new ProfileMode(320, 180, "YUY2", 30)], DefaultMode = 0 },
            CameraSettings = new CameraSettings { Exposure = 0, Gain = 50 },
        };
        using var engine = scenario.CreateEngine();
        Assert.Equal(Start, engine.SimTimeUtc);
        Assert.Equal(TimeSpan.FromSeconds(1), engine.Capture.FrameInterval);

        var added = new List<GroundTruthRecord>();
        engine.Scene.GroundTruthAdded += (_, r) => added.Add(r);
        for (var i = 0; i < 60; i++)
        {
            using var frame = engine.RenderNext();
            Assert.All(added, r => Assert.True(r.StartUtc < frame.TimestampUtc + TimeSpan.FromSeconds(1)));
        }

        Assert.NotEmpty(added);
        Assert.All(added, r => Assert.True(r.StartUtc < Start + TimeSpan.FromSeconds(60)));
        Assert.Equal(added.Count, engine.Scene.GroundTruth.Count);
    }

    [Fact]
    public void Sky_brightness_keyframes_drive_the_scene()
    {
        var scenario = Busy() with { SkyBrightness = [new Keyframe(0, 1), new Keyframe(1, 3)] };
        using var engine = scenario.CreateEngine();
        engine.SetTime(Start + TimeSpan.FromMinutes(30));
        using (engine.RenderNext())
        {
        }

        Assert.Equal(2.0, engine.Scene.SkyBrightnessFactor, 2);
    }

    [Fact]
    public async Task Source_stops_at_the_scenario_end()
    {
        var scenario = Busy() with
        {
            EndUtc = Start + TimeSpan.FromSeconds(10),
            Camera = CameraProfile.DefaultWebcam with { Modes = [new ProfileMode(320, 180, "YUY2", 30)], DefaultMode = 0 },
            CameraSettings = new CameraSettings { Exposure = 0 },
        };
        var engine = scenario.CreateEngine();
        await using var source = new InProcessSimSource(new InProcessSimOptions { Speed = 0, EndTimeUtc = scenario.EndUtc }, TimeProvider.System, engine, ownsEngine: true);
        await source.StartAsync(CancellationToken.None);
        var count = 0;
        await foreach (var frame in source.Frames.ReadAllAsync())
        {
            frame.Dispose();
            count++;
        }

        Assert.Equal(10, count);
    }

    private static void AssertPoisson(double expected, int actual) =>
        Assert.InRange(actual, expected - (4 * Math.Sqrt(expected)), expected + (4 * Math.Sqrt(expected)));
}
