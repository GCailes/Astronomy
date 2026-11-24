using Microsoft.Extensions.Time.Testing;
using SkyCam.Core;

namespace SkyCam.Simulation.Tests;

public class InProcessSimSourceTests
{
    [Fact]
    public async Task Produces_frames_at_the_frame_interval_as_fast_as_possible()
    {
        var options = new InProcessSimOptions
        {
            Scene = TestScenes.Options(),
            Capture = TestScenes.Small(exposure: 0.25),
            StartTimeUtc = TestScenes.Night,
            Speed = 0,
            MaxFrames = 5,
        };
        await using var source = new InProcessSimSource(options, TimeProvider.System);
        await source.StartAsync(CancellationToken.None);

        var frames = new List<(long Seq, DateTimeOffset Time, int Width)>();
        await foreach (var frame in source.Frames.ReadAllAsync())
        {
            using (frame)
            {
                frames.Add((frame.Sequence, frame.TimestampUtc, frame.Image.Width));
            }
        }

        Assert.Equal([0L, 1, 2, 3, 4], frames.Select(f => f.Seq));
        Assert.Equal(TestScenes.Night, frames[0].Time);
        Assert.Equal(TestScenes.Night + TimeSpan.FromSeconds(1), frames[4].Time);
        Assert.All(frames, f => Assert.Equal(640, f.Width));
    }

    [Fact]
    public async Task Paced_frames_follow_the_time_provider()
    {
        var time = new FakeTimeProvider(TestScenes.Night);
        var options = new InProcessSimOptions
        {
            Scene = TestScenes.Options(),
            Capture = TestScenes.Small(exposure: 1.0),
            Speed = 1,
            MaxFrames = 3,
        };
        await using var source = new InProcessSimSource(options, time);
        await source.StartAsync(CancellationToken.None);

        // Nothing arrives until a frame interval of (fake) time has passed.
        await Task.Delay(200);
        Assert.False(source.Frames.TryRead(out _));

        for (var i = 0; i < 3; i++)
        {
            Frame? frame = null;
            for (var attempt = 0; attempt < 200 && !source.Frames.TryRead(out frame); attempt++)
            {
                time.Advance(TimeSpan.FromMilliseconds(100));
                await Task.Delay(5);
            }

            Assert.NotNull(frame);
            using (frame)
            {
                Assert.Equal(TestScenes.Night + TimeSpan.FromSeconds(i), frame.TimestampUtc);
            }
        }
    }

    [Fact]
    public async Task Pause_and_step_render_one_frame_at_a_time()
    {
        var options = new InProcessSimOptions
        {
            Scene = TestScenes.Options(),
            Capture = TestScenes.Small(),
            StartTimeUtc = TestScenes.Night,
            Speed = 0,
        };
        await using var source = new InProcessSimSource(options, TimeProvider.System);
        source.Pause();
        await source.StartAsync(CancellationToken.None);
        await Task.Delay(100);
        Assert.False(source.Frames.TryRead(out _));

        source.Step();
        using var frame = await source.Frames.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, frame.Sequence);
        await Task.Delay(100);
        Assert.False(source.Frames.TryRead(out _));
        await source.StopAsync();
    }

    [Fact]
    public async Task Ground_truth_is_written_to_a_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"skycam-gt-{Guid.NewGuid():N}.jsonl");
        try
        {
            var options = new InProcessSimOptions
            {
                Scene = TestScenes.Options(),
                Capture = TestScenes.Small(),
                StartTimeUtc = TestScenes.Night,
                Speed = 0,
                MaxFrames = 1,
                GroundTruthPath = path,
            };
            await using (var source = new InProcessSimSource(options, TimeProvider.System))
            {
                source.Engine.Inject(TestScenes.BrightMeteor(TestScenes.Night));
                await source.StartAsync(CancellationToken.None);
                await foreach (var frame in source.Frames.ReadAllAsync())
                {
                    frame.Dispose();
                }
            }

            var records = GroundTruth.GroundTruthLog.ReadFile(path);
            Assert.Single(records);
            Assert.Equal("meteor", records[0].Type);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
