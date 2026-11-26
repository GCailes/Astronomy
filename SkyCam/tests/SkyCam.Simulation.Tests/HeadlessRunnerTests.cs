using SkyCam.Core;
using SkyCam.Core.Sources;
using SkyCam.Simulation.GroundTruth;
using SkyCam.Simulation.Scenarios;

namespace SkyCam.Simulation.Tests;

public sealed class HeadlessRunnerTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"skycam-headless-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static Scenario TestBurst() =>
        Scenario.Load(Path.Combine(ScenarioTests.RepoRoot(), "scenarios", "test-burst-10min.json")) with { Camera = TestScenes.IdealWebcam };

    [Fact]
    public async Task Writes_frames_ground_truth_and_a_summary()
    {
        var scenario = TestBurst();
        var start = scenario.StartUtc!.Value;
        var summary = await HeadlessRunner.RunAsync(
            scenario,
            new HeadlessRunOptions
            {
                OutputFolder = _folder,
                EndUtc = start + TimeSpan.FromSeconds(30),
                Camera = new CameraSettings { Width = 1280, Height = 720 },
            },
            TimeProvider.System);

        Assert.Equal(30, summary.FramesRendered);
        Assert.Equal(30, summary.FramesWritten);
        Assert.Equal(1280, summary.Camera.Width);
        var files = Directory.GetFiles(_folder, "frame_*.jpg").Order(StringComparer.Ordinal).ToList();
        Assert.Equal(30, files.Count);
        Assert.Equal(HeadlessRunner.FrameFileName(start, FrameFormat.Jpeg), Path.GetFileName(files[0]));
        Assert.True(File.Exists(Path.Combine(_folder, HeadlessRunSummary.FileName)));

        var truth = GroundTruthLog.ReadFile(Path.Combine(_folder, GroundTruthLog.DefaultFileName));
        Assert.Equal(summary.GroundTruthRecords, truth.Count);
        Assert.All(truth, t => Assert.True(t.StartUtc < start + TimeSpan.FromSeconds(30)));
        Assert.All(truth, t => Assert.Equal(1280, t.ImageWidth));
    }

    [Fact]
    public async Task Same_seed_gives_the_same_frames()
    {
        var scenario = TestBurst();
        var options = new HeadlessRunOptions { OutputFolder = Path.Combine(_folder, "a"), MaxFrames = 3, Camera = new CameraSettings { Width = 1280, Height = 720 } };
        await HeadlessRunner.RunAsync(scenario, options, TimeProvider.System);
        await HeadlessRunner.RunAsync(scenario, options with { OutputFolder = Path.Combine(_folder, "b") }, TimeProvider.System);
        var a = Directory.GetFiles(Path.Combine(_folder, "a"), "*.jpg").Order(StringComparer.Ordinal).Select(File.ReadAllBytes).ToList();
        var b = Directory.GetFiles(Path.Combine(_folder, "b"), "*.jpg").Order(StringComparer.Ordinal).Select(File.ReadAllBytes).ToList();
        Assert.Equal(3, a.Count);
        Assert.Equal(a, b);
    }

    [Fact]
    public async Task Replay_plays_the_output_with_the_simulated_timestamps()
    {
        var scenario = TestBurst();
        var start = scenario.StartUtc!.Value;
        await HeadlessRunner.RunAsync(
            scenario,
            new HeadlessRunOptions { OutputFolder = _folder, MaxFrames = 5, Format = FrameFormat.Png, Camera = new CameraSettings { Width = 1280, Height = 720 } },
            TimeProvider.System);

        await using var replay = new ReplaySource(new ReplayOptions { Path = _folder, Speed = 0 }, TimeProvider.System);
        await replay.StartAsync(CancellationToken.None);
        var stamps = new List<DateTimeOffset>();
        await foreach (var frame in replay.Frames.ReadAllAsync())
        {
            using (frame)
            {
                Assert.Equal(1280, frame.Image.Width);
                stamps.Add(frame.TimestampUtc);
            }
        }

        Assert.Equal(Enumerable.Range(0, 5).Select(i => start + TimeSpan.FromSeconds(i)), stamps);
    }
}
