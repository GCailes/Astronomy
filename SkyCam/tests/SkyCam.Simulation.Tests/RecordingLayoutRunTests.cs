using Microsoft.Extensions.Time.Testing;
using SkyCam.Core;
using SkyCam.Core.Recordings;
using SkyCam.Simulation.GroundTruth;
using SkyCam.Simulation.Scenarios;

namespace SkyCam.Simulation.Tests;

/// <summary>Headless runs written in the recorder's own layout, and periodic meteors.</summary>
public sealed class RecordingLayoutRunTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"skycam-simrec-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static Scenario Fisheye() =>
        Scenario.Load(Path.Combine(ScenarioTests.RepoRoot(), "scenarios", "fisheye-periodic-meteors-1h.json"));

    /// <summary>A UTC local zone, so the night folder doesn't depend on the PC running the test.</summary>
    private static TimeProvider UtcZone()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        time.SetLocalTimeZone(TimeZoneInfo.Utc);
        return time;
    }

    [Fact]
    public async Task Recording_layout_matches_what_the_recorder_writes()
    {
        var scenario = Fisheye();
        var start = scenario.StartUtc!.Value;
        var summary = await HeadlessRunner.RunAsync(
            scenario,
            new HeadlessRunOptions
            {
                OutputFolder = _root,
                Layout = OutputLayout.Recording,
                EndUtc = start + TimeSpan.FromSeconds(40),
                Camera = new CameraSettings { Width = 1280, Height = 720 },
                MinFreeGb = 0,
            },
            UtcZone());

        // 01:00 UTC on 14 Dec belongs to the night of the 13th.
        var night = Path.Combine(_root, "2026", "2026-12-13");
        var id = "20261214_010000";
        Assert.Equal(id, summary.SessionId);
        Assert.Equal(Path.Combine(night, "continuous"), summary.FramesFolder);

        var frames = Directory.GetFiles(Path.Combine(night, "continuous"), "frame_*.jpg");
        Assert.Equal(summary.FramesWritten, frames.Length);
        Assert.True(frames.Length is > 80 and < 90, $"{frames.Length} frames in 40 s (expected ~2.1 fps)");
        foreach (var name in new[] { $"recording_{id}.json", $"recording_{id}.csv", $"recording_{id}.log", $"groundtruth_{id}.jsonl", $"simulation_{id}.json" })
        {
            Assert.True(File.Exists(Path.Combine(night, "logs", name)), name);
        }

        Assert.Empty(Directory.GetFiles(Path.Combine(night, "logs"), "groundtruth_pending_*"));

        // The Viewer's index sees one proper recorder session, not "(no sidecar)" images.
        var nights = RecordingIndex.Scan(_root);
        var session = Assert.Single(Assert.Single(nights).Sessions);
        Assert.Equal(RecordingSessionKind.Recorded, session.Kind);
        Assert.Equal(frames.Length, session.FrameCount);
        Assert.Equal(200, session.Gain);
        var info = session.Info!;
        Assert.Equal("simulator", info.Source.Kind);
        Assert.Equal(start, info.StartedUtc);
        Assert.Equal(start, info.FirstFrameUtc);
        Assert.NotNull(info.StoppedUtc);
        Assert.True(info.StoppedUtc <= start + TimeSpan.FromSeconds(41), "the session's times are simulated time, not the wall clock");
        Assert.Equal(0, info.Gaps);
        Assert.True(info.Coverage > 0.95, $"coverage {info.Coverage}");

        var loaded = RecordingIndex.LoadFrames(session);
        Assert.Equal(frames.Length, loaded.Count);

        // The ground truth includes the periodic meteors (the first half an interval in: 15 s ± 5 s).
        var truth = GroundTruthLog.ReadFile(summary.GroundTruthPath!);
        Assert.Equal(summary.GroundTruthRecords, truth.Count);
        var periodic = Assert.Single(truth, t => t.Label == "periodic");
        Assert.InRange(periodic.StartUtc, start + TimeSpan.FromSeconds(10), start + TimeSpan.FromSeconds(20));
        Assert.Equal(1280, periodic.ImageWidth);
    }

    [Fact]
    public async Task Png_is_refused_in_the_recording_layout()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => HeadlessRunner.RunAsync(
            Fisheye(),
            new HeadlessRunOptions { OutputFolder = _root, Layout = OutputLayout.Recording, Format = FrameFormat.Png, MaxFrames = 1 },
            UtcZone()));
    }

    [Fact]
    public void Periodic_meteors_arrive_on_the_beat()
    {
        var start = TestScenes.Night;
        var end = start + TimeSpan.FromMinutes(10);
        var scenario = new Scenario
        {
            Name = "beat",
            StartUtc = start,
            EndUtc = end,
            Meteors = new MeteorScenario { Periodic = new PeriodicMeteors { IntervalSeconds = 60, FirstAfterSeconds = 10 } },
        };

        var meteors = new ScenarioDriver(scenario, start, end).Events;
        Assert.Equal(Enumerable.Range(0, 10).Select(i => start + TimeSpan.FromSeconds(10 + (60 * i))), meteors.Select(m => m.StartUtc));
        Assert.All(meteors, m => Assert.Equal("periodic", m.Label));
        Assert.All(meteors, m => Assert.Equal(SimObjectTypes.Meteor, m.Type));

        // Places and directions still vary.
        Assert.True(meteors.Select(m => m.ToGroundTruth(new Rendering.FisheyeProjection(1280, 720, new Rendering.OpticsOptions())).Parameters!["startAzimuthDeg"]).Distinct().Count() > 5);
    }

    [Fact]
    public void Periodic_jitter_stays_within_bounds_and_is_repeatable()
    {
        var start = TestScenes.Night;
        var end = start + TimeSpan.FromHours(1);
        var scenario = new Scenario
        {
            Name = "jitter",
            Seed = 9,
            StartUtc = start,
            EndUtc = end,
            Meteors = new MeteorScenario { Periodic = new PeriodicMeteors { IntervalSeconds = 30, JitterSeconds = 5 } },
        };

        var a = new ScenarioDriver(scenario, start, end).Events.Select(m => m.StartUtc).ToList();
        var b = new ScenarioDriver(scenario, start, end).Events.Select(m => m.StartUtc).ToList();
        Assert.Equal(a, b);
        Assert.Equal(120, a.Count);
        for (var i = 0; i < a.Count; i++)
        {
            var beat = start + TimeSpan.FromSeconds(15 + (30 * i));
            Assert.InRange(a[i], beat - TimeSpan.FromSeconds(5), beat + TimeSpan.FromSeconds(5));
        }

        Assert.Contains(a, t => (t - start).TotalSeconds % 30 != 15);
    }

    [Fact]
    public void Ground_truth_bounds_cover_the_track()
    {
        var meteor = TestScenes.BrightMeteor(TestScenes.Night);
        var record = meteor.ToGroundTruth(new Rendering.FisheyeProjection(1280, 720, new Rendering.OpticsOptions()));
        var box = record.Bounds!;
        Assert.All(record.Track, p =>
        {
            Assert.InRange(p.X, box.X, box.X + box.Width);
            Assert.InRange(p.Y, box.Y, box.Y + box.Height);
        });
        Assert.True(box.Overlaps(new PixelBox(box.X + box.Width - 1, box.Y, 50, 50)));
        Assert.False(box.Overlaps(new PixelBox(box.X + box.Width, box.Y, 50, 50)));
        Assert.Null(PixelBox.Around([], 10, 100, 100));
    }
}
