using System.Threading.Channels;
using Microsoft.Extensions.Time.Testing;
using SkyCam.Core.Sources;

namespace SkyCam.Core.Tests;

public sealed class ReplaySourceTests : IDisposable
{
    private static readonly DateTimeOffset Night = new(2026, 12, 14, 2, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly TempImageFolder _folder = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 23, 12, 0, 0, TimeSpan.Zero));

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task Unpaced_folder_with_timestamped_names_plays_every_frame_in_order()
    {
        for (var i = 0; i < 5; i++)
        {
            _folder.Add($"sky_{Night.AddSeconds(i * 2):yyyyMMdd_HHmmss}_000.png", (byte)(i * 10));
        }

        await using var source = new ReplaySource(new ReplayOptions { Path = _folder.Path, Speed = 0 }, _time);
        await source.StartAsync(CancellationToken.None);
        var frames = await ReadAllAsync(source.Frames);

        Assert.Equal(5, frames.Count);
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(i, frames[i].Sequence);
            Assert.Equal(Night.AddSeconds(i * 2), frames[i].TimestampUtc);
            Assert.Equal(i * 10, frames[i].Pixel);
        }

        Assert.Equal(0, source.DroppedFrames);
    }

    [Fact]
    public async Task Timestamped_files_play_in_time_order_not_name_order()
    {
        _folder.Add($"a_{Night.AddSeconds(2):yyyyMMdd_HHmmss}.png", 30);
        _folder.Add($"b_{Night:yyyyMMdd_HHmmss}.png", 10);
        _folder.Add($"c_{Night.AddSeconds(1):yyyyMMdd_HHmmss}.png", 20);

        await using var source = new ReplaySource(new ReplayOptions { Path = _folder.Path, Speed = 0 }, _time);
        await source.StartAsync(CancellationToken.None);
        var frames = await ReadAllAsync(source.Frames);

        Assert.Equal([10, 20, 30], frames.Select(f => f.Pixel));
        Assert.Equal([Night, Night.AddSeconds(1), Night.AddSeconds(2)], frames.Select(f => f.TimestampUtc));
    }

    [Fact]
    public async Task Folder_without_timestamps_uses_fixed_interval_from_time_provider_now()
    {
        _folder.Add("img_b.png", 2);
        _folder.Add("img_a.png", 1);
        _folder.Add("img_c.png", 3);

        var options = new ReplayOptions { Path = _folder.Path, Speed = 0, FrameInterval = TimeSpan.FromMilliseconds(250) };
        await using var source = new ReplaySource(options, _time);
        await source.StartAsync(CancellationToken.None);
        var frames = await ReadAllAsync(source.Frames);

        var start = _time.GetUtcNow();
        Assert.Equal([1, 2, 3], frames.Select(f => f.Pixel));
        Assert.Equal([0L, 1L, 2L], frames.Select(f => f.Sequence));
        Assert.Equal(
            [start, start.AddMilliseconds(250), start.AddMilliseconds(500)],
            frames.Select(f => f.TimestampUtc));
    }

    [Fact]
    public async Task Folder_without_timestamps_uses_StartTimeUtc_when_given()
    {
        _folder.Add("a.png", 1);
        _folder.Add("b.png", 2);

        var options = new ReplayOptions { Path = _folder.Path, Speed = 0, StartTimeUtc = Night, FrameInterval = TimeSpan.FromSeconds(1) };
        await using var source = new ReplaySource(options, _time);
        await source.StartAsync(CancellationToken.None);
        var frames = await ReadAllAsync(source.Frames);

        Assert.Equal([Night, Night.AddSeconds(1)], frames.Select(f => f.TimestampUtc));
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(10.0)]
    [InlineData(50.0)]
    public async Task Paced_playback_releases_each_frame_at_original_spacing_divided_by_speed(double speed)
    {
        for (var i = 0; i < 4; i++)
        {
            _folder.Add($"f_{Night.AddSeconds(i):yyyyMMdd_HHmmss}.png", (byte)i);
        }

        var time = new TimerSignallingTimeProvider(_time.GetUtcNow());
        await using var source = new ReplaySource(new ReplayOptions { Path = _folder.Path, Speed = speed }, time);
        await source.StartAsync(CancellationToken.None);

        using (var first = await ReadOneAsync(source.Frames))
        {
            Assert.Equal(0, first.Sequence);
        }

        // Frames are 1 s apart in the recording, so frame i is due at i * (1000 / speed) ms of (fake) playback time.
        var advanced = TimeSpan.Zero;
        for (var i = 1; i < 4; i++)
        {
            var due = TimeSpan.FromMilliseconds(i * 1000 / speed);
            var almost = due - TimeSpan.FromMilliseconds(1);

            // Only move the clock once the replay loop is parked on its pacing timer for frame i. Advancing while it
            // is between reading the clock and arming the timer would schedule the frame a whole interval late.
            await time.WaitForTimerAsync(Timeout);
            time.Advance(almost - advanced);
            await Task.Delay(100); // give the replay loop real time to (wrongly) release the frame early
            Assert.False(source.Frames.TryRead(out _), $"frame {i} released before its due time");

            time.Advance(due - almost);
            advanced = due;
            using var frame = await ReadOneAsync(source.Frames);
            Assert.Equal(i, frame.Sequence);
            Assert.Equal(Night.AddSeconds(i), frame.TimestampUtc);
        }
    }

    [Fact]
    public async Task Loop_restarts_with_increasing_sequence_and_timestamps()
    {
        for (var i = 0; i < 3; i++)
        {
            _folder.Add($"f_{Night.AddSeconds(i):yyyyMMdd_HHmmss}.png", (byte)(i + 1));
        }

        await using var source = new ReplaySource(new ReplayOptions { Path = _folder.Path, Speed = 0, Loop = true }, _time);
        await source.StartAsync(CancellationToken.None);

        var frames = new List<FrameInfo>();
        for (var i = 0; i < 8; i++)
        {
            using var frame = await ReadOneAsync(source.Frames);
            frames.Add(FrameInfo.From(frame));
        }

        await source.StopAsync();

        Assert.Equal(Enumerable.Range(0, 8).Select(i => (long)i), frames.Select(f => f.Sequence));
        Assert.Equal([1, 2, 3, 1, 2, 3, 1, 2], frames.Select(f => f.Pixel));
        Assert.Equal(Enumerable.Range(0, 8).Select(i => Night.AddSeconds(i)), frames.Select(f => f.TimestampUtc));
    }

    [Fact]
    public async Task Video_file_plays_every_frame_with_timestamps_from_its_frame_rate()
    {
        var video = Path.Combine(_folder.Path, "clip.avi");
        using (var writer = new OpenCvSharp.VideoWriter(video, OpenCvSharp.FourCC.MJPG, 4, new OpenCvSharp.Size(32, 16), isColor: false))
        {
            Assert.True(writer.IsOpened(), "could not create a test video");
            for (var i = 0; i < 6; i++)
            {
                using var mat = new OpenCvSharp.Mat(16, 32, OpenCvSharp.MatType.CV_8UC1, new OpenCvSharp.Scalar(i * 40));
                writer.Write(mat);
            }
        }

        var options = new ReplayOptions { Path = video, Speed = 0, StartTimeUtc = Night };
        await using var source = new ReplaySource(options, _time);
        await source.StartAsync(CancellationToken.None);
        var frames = await ReadAllAsync(source.Frames);

        Assert.Equal(Enumerable.Range(0, 6).Select(i => (long)i), frames.Select(f => f.Sequence));
        Assert.Equal(Enumerable.Range(0, 6).Select(i => Night.AddMilliseconds(250 * i)), frames.Select(f => f.TimestampUtc));
        Assert.All(frames.Zip(Enumerable.Range(0, 6)), x => Assert.InRange(x.First.Pixel, (x.Second * 40) - 8, (x.Second * 40) + 8));
    }

    [Fact]
    public async Task Stop_completes_the_channel()
    {
        _folder.Add("a.png", 1);
        await using var source = new ReplaySource(new ReplayOptions { Path = _folder.Path, Speed = 1, Loop = true }, _time);
        await source.StartAsync(CancellationToken.None);

        await source.StopAsync();
        await source.Frames.Completion.WaitAsync(Timeout);
    }

    [Fact]
    public void Missing_path_throws()
    {
        var options = new ReplayOptions { Path = Path.Combine(_folder.Path, "nope") };
        Assert.Throws<FileNotFoundException>(() => new ReplaySource(options, _time));
    }

    [Fact]
    public void Empty_folder_throws()
    {
        var options = new ReplayOptions { Path = _folder.Path };
        Assert.Throws<FileNotFoundException>(() => new ReplaySource(options, _time));
    }

    [Theory]
    [InlineData("frame_20261214_021530", "2026-12-14T02:15:30.000Z")]
    [InlineData("frame_20261214_021530_250", "2026-12-14T02:15:30.250Z")]
    [InlineData("2026-12-14T02-15-30.5", "2026-12-14T02:15:30.500Z")]
    [InlineData("sky 2026-12-14 02:15:30", "2026-12-14T02:15:30.000Z")]
    [InlineData("cam1_20261214-021530.123", "2026-12-14T02:15:30.123Z")]
    public void Parses_timestamps_from_file_names(string name, string expected)
    {
        Assert.Equal(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), ImageFolderMedia.TryParseTimestamp(name));
    }

    [Theory]
    [InlineData("image_001")]
    [InlineData("20261399_250000")]
    [InlineData("frame")]
    public void Returns_null_for_names_without_a_valid_timestamp(string name)
    {
        Assert.Null(ImageFolderMedia.TryParseTimestamp(name));
    }

    private static async Task<Frame> ReadOneAsync(ChannelReader<Frame> reader) =>
        await reader.ReadAsync().AsTask().WaitAsync(Timeout);

    private static async Task<List<FrameInfo>> ReadAllAsync(ChannelReader<Frame> reader)
    {
        var result = new List<FrameInfo>();
        await foreach (var frame in reader.ReadAllAsync().WithCancellation(new CancellationTokenSource(Timeout).Token))
        {
            using (frame)
            {
                result.Add(FrameInfo.From(frame));
            }
        }

        return result;
    }

    private sealed record FrameInfo(long Sequence, DateTimeOffset TimestampUtc, int Pixel)
    {
        public static FrameInfo From(Frame frame) =>
            new(frame.Sequence, frame.TimestampUtc, frame.Image.At<byte>(0, 0));
    }
}
