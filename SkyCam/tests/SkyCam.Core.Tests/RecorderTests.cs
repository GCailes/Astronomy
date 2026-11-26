using System.Globalization;
using Microsoft.Extensions.Time.Testing;
using OpenCvSharp;
using SkyCam.Core.Recording;
using SkyCam.Core.Sources;
using SkyCam.Core.Storage;

namespace SkyCam.Core.Tests;

public sealed class FrameDecimatorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 20, 0, 0, TimeSpan.Zero);

    private static int Kept(FrameDecimator d, double cameraFps, double seconds, Func<int, double>? jitterSeconds = null)
    {
        var kept = 0;
        var count = (int)Math.Round(seconds * cameraFps);
        for (var i = 0; i < count; i++)
        {
            var t = T0 + TimeSpan.FromSeconds((i / cameraFps) + (jitterSeconds?.Invoke(i) ?? 0));
            if (d.ShouldKeep(t))
            {
                kept++;
            }
        }

        return kept;
    }

    [Fact]
    public void Thirty_fps_to_one_fps_keeps_one_frame_per_second()
    {
        // The first frame within a tenth of an interval of each due time is kept, so the window holds 60 or 61.
        Assert.InRange(Kept(new FrameDecimator(1), 30, 60), 60, 61);
        Assert.InRange(Kept(new FrameDecimator(1), 30, 3600), 3600, 3601);
    }

    [Fact]
    public void Camera_rate_that_does_not_divide_the_target_still_averages_the_target()
    {
        // Exposure 0 on the 4K fisheye: 2.13 fps in, 1 fps out.
        var kept = Kept(new FrameDecimator(1), 2.13, 600);
        Assert.InRange(kept, 595, 601);
    }

    [Fact]
    public void Matching_rates_with_jitter_keep_every_frame()
    {
        var rng = new Random(1);
        Assert.Equal(100, Kept(new FrameDecimator(1), 1, 100, _ => (rng.NextDouble() - 0.5) * 0.06));
    }

    [Fact]
    public void Zero_target_keeps_all_frames()
    {
        var d = new FrameDecimator(0);
        Assert.True(d.KeepsAll);
        Assert.Equal(300, Kept(d, 30, 10));
    }

    [Fact]
    public void After_a_gap_the_grid_restarts_without_a_burst()
    {
        var d = new FrameDecimator(1);
        Assert.True(d.ShouldKeep(T0));
        Assert.True(d.ShouldKeep(T0.AddSeconds(10)));      // after a 10 s gap
        Assert.False(d.ShouldKeep(T0.AddSeconds(10.3)));   // no catch-up burst
        Assert.True(d.ShouldKeep(T0.AddSeconds(11)));
    }

    [Fact]
    public void Reset_keeps_the_next_frame()
    {
        var d = new FrameDecimator(1);
        Assert.True(d.ShouldKeep(T0));
        Assert.False(d.ShouldKeep(T0.AddSeconds(0.5)));
        d.Reset();
        Assert.True(d.ShouldKeep(T0.AddSeconds(0.6)));
    }
}

public sealed class RecordingScheduleTests
{
    private static readonly SunBelowSchedule Site = new(52.5, -1.5);

    [Fact]
    public void Geminid_night_is_active_at_night_and_inactive_by_day()
    {
        Assert.True(Site.IsActive(new DateTimeOffset(2026, 12, 14, 22, 0, 0, TimeSpan.Zero)));
        Assert.True(Site.IsActive(new DateTimeOffset(2026, 12, 15, 3, 0, 0, TimeSpan.Zero)));
        Assert.False(Site.IsActive(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero)));
        Assert.False(Site.IsActive(new DateTimeOffset(2026, 12, 14, 16, 30, 0, TimeSpan.Zero))); // civil twilight
    }

    [Fact]
    public void Window_runs_from_nautical_dusk_to_nautical_dawn()
    {
        var noon = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        var dusk = Site.NextChange(noon);
        Assert.NotNull(dusk);
        Assert.InRange(dusk.Value.TimeOfDay, TimeSpan.FromHours(16.75), TimeSpan.FromHours(17.75));

        var dawn = Site.NextChange(dusk.Value.AddMinutes(1));
        Assert.NotNull(dawn);
        Assert.Equal(new DateOnly(2026, 12, 15), DateOnly.FromDateTime(dawn.Value.UtcDateTime));
        Assert.InRange(dawn.Value.TimeOfDay, TimeSpan.FromHours(6.25), TimeSpan.FromHours(7.5));

        // Plan §9.1: about 13.5 h around midwinter at 52.5° N.
        Assert.InRange((dawn.Value - dusk.Value).TotalHours, 13.0, 14.0);
    }

    [Fact]
    public void Midsummer_at_high_latitude_never_gets_dark()
    {
        var north = new SunBelowSchedule(65, 0);
        var midsummer = new DateTimeOffset(2026, 6, 21, 0, 0, 0, TimeSpan.Zero);
        Assert.False(north.IsActive(midsummer));
        Assert.Null(north.NextChange(midsummer));
    }

    [Fact]
    public void Always_schedule_is_always_active()
    {
        Assert.True(AlwaysRecordSchedule.Instance.IsActive(DateTimeOffset.UnixEpoch));
        Assert.Null(AlwaysRecordSchedule.Instance.NextChange(DateTimeOffset.UnixEpoch));
    }
}

public sealed class FrameLazyDecodeTests
{
    [Fact]
    public void Encoded_frame_decodes_only_when_the_image_is_read()
    {
        var jpeg = RecorderTestData.Jpeg(32, 16, 100);
        using var frame = Frame.FromEncoded(jpeg, DateTimeOffset.UnixEpoch, 0, CameraSettings.Unknown);
        Assert.False(frame.IsDecoded);
        Assert.Equal(jpeg.Length, frame.Encoded!.Value.Length);

        using var clone = frame.Clone();
        Assert.False(clone.IsDecoded);

        Assert.Equal(32, frame.Image.Width);
        Assert.Equal(16, frame.Image.Height);
        Assert.True(frame.IsDecoded);
        Assert.False(clone.IsDecoded);
    }

    [Fact]
    public void Undecodable_bytes_throw_on_access()
    {
        using var frame = Frame.FromEncoded(new byte[] { 0xFF, 0xD8, 1, 2, 3, 4 }, DateTimeOffset.UnixEpoch, 0, CameraSettings.Unknown);
        Assert.Throws<InvalidDataException>(() => frame.Image);
    }

    [Fact]
    public void Disposed_encoded_frame_refuses_access()
    {
        var frame = Frame.FromEncoded(RecorderTestData.Jpeg(8, 8, 10), DateTimeOffset.UnixEpoch, 0, CameraSettings.Unknown);
        frame.Dispose();
        Assert.Throws<ObjectDisposedException>(() => frame.Image);
    }
}

public sealed class ContinuousRecorderTests : IDisposable
{
    private static readonly DateTimeOffset Night = new(2026, 12, 14, 20, 0, 0, TimeSpan.Zero);
    private static readonly CameraSettings Camera = new()
    {
        Width = 32, Height = 16, FourCC = "MJPG", AutoExposure = false, Exposure = 0, Gain = 200, Backend = "test",
    };

    private readonly TempImageFolder _root = new();
    private readonly FakeTimeProvider _time = new(Night);

    public void Dispose() => _root.Dispose();

    private ContinuousRecorder Create(double fps = 1, IDiskSpaceProvider? disk = null, IRecordingSchedule? schedule = null, int queue = 64, double minFreeGb = 1) =>
        new(
            new RecorderOptions
            {
                Root = _root.Path,
                TargetFps = fps,
                MinFreeGb = minFreeGb,
                QueueCapacity = queue,
                Schedule = schedule,
                Source = new SourceInfo("Test camera", "webcam", "test-path"),
                Software = new SoftwareInfo("SkyCam.Tests", "1.2.3"),
            },
            _time,
            disk ?? new FakeDisk(100L << 30));

    private static Frame EncodedFrame(DateTimeOffset t, long sequence, byte value = 100) =>
        Frame.FromEncoded(RecorderTestData.Jpeg(32, 16, value), t, sequence, Camera);

    private string ContinuousFolder(DateOnly night) =>
        Path.Combine(_root.Path, night.Year.ToString(CultureInfo.InvariantCulture), night.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "continuous");

    private string LogsFolder(DateOnly night) => Path.Combine(Path.GetDirectoryName(ContinuousFolder(night))!, "logs");

    [Fact]
    public void Frame_file_name_matches_the_replay_timestamp_format()
    {
        var t = new DateTimeOffset(2026, 12, 14, 2, 15, 30, 250, TimeSpan.Zero);
        var name = RecordingLayout.ContinuousFrameFileName(t);
        Assert.Equal("frame_20261214_021530_250.jpg", name);
        Assert.Equal(t, ImageFolderMedia.TryParseTimestamp(Path.GetFileNameWithoutExtension(name)));

        // Local time is irrelevant: names are UTC.
        Assert.Equal(name, RecordingLayout.ContinuousFrameFileName(t.ToOffset(TimeSpan.FromHours(5))));
    }

    [Fact]
    public async Task Records_decimated_passthrough_frames_into_the_night_folder()
    {
        var recorder = Create(fps: 1);
        var originals = new List<byte[]>();
        for (var i = 0; i < 12; i++)
        {
            // 4 fps for 3 s; the timestamps cross midnight UTC, which must not split the night.
            var t = new DateTimeOffset(2026, 12, 14, 23, 59, 59, TimeSpan.Zero).AddMilliseconds(i * 250);
            using var frame = EncodedFrame(t, i, (byte)(50 + i));
            var result = recorder.Offer(frame);
            if (result == OfferResult.Queued)
            {
                originals.Add(frame.Encoded!.Value.ToArray());
            }
        }

        await recorder.StopAsync();

        var folder = ContinuousFolder(new DateOnly(2026, 12, 14));
        var files = Directory.GetFiles(folder, "*.jpg").Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(3, files.Length);
        Assert.Equal(
            ["frame_20261214_235959_000.jpg", "frame_20261215_000000_000.jpg", "frame_20261215_000001_000.jpg"],
            files.Select(p => Path.GetFileName(p)!));
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(originals[i], await File.ReadAllBytesAsync(files[i])); // byte-for-byte passthrough
        }

        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
        var stats = recorder.Stats;
        Assert.Equal(RecorderState.Stopped, stats.State);
        Assert.Equal(3, stats.FramesWritten);
        Assert.Equal(3, stats.PassthroughFrames);
        Assert.Equal(9, stats.FramesSkippedByDecimation);
        Assert.Equal(originals.Sum(o => (long)o.Length), stats.BytesWritten);
    }

    [Fact]
    public async Task Stop_racing_offers_from_another_thread_leaves_one_complete_session()
    {
        // The app's frame reader keeps offering frames on its own thread while Stop runs on the UI thread.
        for (var run = 0; run < 20; run++)
        {
            var root = Path.Combine(_root.Path, $"run{run}");
            var recorder = new ContinuousRecorder(
                new RecorderOptions { Root = root, TargetFps = 0, MinFreeGb = 1 },
                _time,
                new FakeDisk(100L << 30));
            var offered = 0;
            using var started = new ManualResetEventSlim(false);
            var offering = Task.Run(() =>
            {
                for (var i = 0; ; i++)
                {
                    using var frame = EncodedFrame(Night.AddMilliseconds(i), i);
                    var result = recorder.Offer(frame);
                    if (result == OfferResult.NotRecording)
                    {
                        return;
                    }

                    offered += result == OfferResult.Queued ? 1 : 0;
                    if (i == 5)
                    {
                        started.Set();
                    }
                }
            });

            started.Wait(TimeSpan.FromSeconds(10));
            await recorder.StopAsync();
            await offering.WaitAsync(TimeSpan.FromSeconds(10));

            var night = Path.Combine(root, "2026", "2026-12-14");
            var sidecars = Directory.GetFiles(Path.Combine(night, "logs"), "recording_*.json");
            var info = await RecordingSessionInfo.ReadAsync(Assert.Single(sidecars));
            Assert.Equal("stopped", info.StopReason);
            Assert.NotNull(info.StoppedUtc);
            var frames = Directory.GetFiles(Path.Combine(night, "continuous"), "*.jpg").Length;
            var csvLines = File.ReadAllLines(Path.Combine(night, "logs", info.CsvFile!)).Length - 1;
            Assert.Equal(offered, frames);
            Assert.Equal(frames, info.FramesWritten);
            Assert.Equal(frames, csvLines);
            Assert.Empty(Directory.GetFiles(Path.Combine(night, "continuous"), "*.tmp"));
        }
    }

    [Fact]
    public async Task Writes_a_session_sidecar_and_csv()
    {
        var recorder = Create(fps: 0);
        var sizes = new List<int>();
        for (var i = 0; i < 4; i++)
        {
            using var frame = EncodedFrame(Night.AddSeconds(i * 0.5), 10 + i, (byte)(20 * i));
            Assert.Equal(OfferResult.Queued, recorder.Offer(frame));
            sizes.Add(frame.Encoded!.Value.Length);
        }

        _time.Advance(TimeSpan.FromMinutes(1));
        await recorder.StopAsync();

        var logs = LogsFolder(new DateOnly(2026, 12, 14));
        var info = await RecordingSessionInfo.ReadAsync(Path.Combine(logs, "recording_20261214_200000.json"));
        Assert.Equal("20261214_200000", info.SessionId);
        Assert.Equal("continuous", info.Kind);
        Assert.Equal(Night, info.StartedUtc);
        Assert.Equal(Night.AddMinutes(1), info.StoppedUtc);
        Assert.Equal("stopped", info.StopReason);
        Assert.Equal(new SourceInfo("Test camera", "webcam", "test-path"), info.Source);
        Assert.Equal(new SoftwareInfo("SkyCam.Tests", "1.2.3"), info.Software);
        Assert.Equal(Camera, info.CameraAtStart);
        Assert.Equal(4, info.FramesWritten);
        Assert.Equal(sizes.Sum(), info.BytesWritten);
        Assert.Equal(sizes.Min(), info.MinFrameBytes);
        Assert.Equal(sizes.Max(), info.MaxFrameBytes);
        Assert.Equal(4, info.PassthroughFrames);
        Assert.Equal(0, info.ReencodedFrames);
        Assert.Equal(0, info.TargetFps);
        Assert.Equal("always", info.Schedule);
        Assert.Equal(Night, info.FirstFrameUtc);
        Assert.Equal(Night.AddSeconds(1.5), info.LastFrameUtc);
        Assert.Equal("frame_20261214_200000_000.jpg", info.FirstFile);
        Assert.Equal([ContinuousFolder(new DateOnly(2026, 12, 14))], info.Folders);
        Assert.Equal(100L << 30, info.FreeBytesAtStart);

        var csv = await File.ReadAllLinesAsync(Path.Combine(logs, info.CsvFile!));
        Assert.Equal("timestamp_utc,sequence,file,bytes,exposure,gain,auto_exposure,encoding,exposure_s,interval_ms,gap_ms", csv[0]);
        Assert.Equal(5, csv.Length);
        Assert.Equal($"2026-12-14T20:00:00.500Z,11,frame_20261214_200000_500.jpg,{sizes[1]},0,200,0,passthrough,0.46009,500,", csv[2]);

        // Exposure 0 ≈ 0.46 s every 0.5 s: 92 % coverage, no gaps.
        Assert.Equal(0.9202, info.Coverage!.Value, 3);
        Assert.Equal(0, info.Gaps);
        Assert.Equal(0.5, info.MeanFrameIntervalSeconds);

        var log = await File.ReadAllTextAsync(Path.Combine(logs, info.LogFile!));
        Assert.Contains("Session 20261214_200000 started", log, StringComparison.Ordinal);
        Assert.Contains("ended (stopped): 4 frames", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Recorded_folder_replays_with_the_original_timestamps()
    {
        var recorder = Create(fps: 0);
        for (var i = 0; i < 3; i++)
        {
            using var frame = EncodedFrame(Night.AddSeconds(i), i);
            recorder.Offer(frame);
        }

        await recorder.StopAsync();
        using var media = new ImageFolderMedia(ContinuousFolder(new DateOnly(2026, 12, 14)), TimeSpan.FromSeconds(1));
        Assert.True(media.TimestampsFromFileNames);
        Assert.Equal(Night, media.OriginalStartUtc);
        Assert.Equal(3, media.Count);
        Assert.Equal(32, media.Width);
    }

    [Fact]
    public async Task Frames_without_jpeg_bytes_are_encoded()
    {
        var recorder = Create(fps: 0);
        using (var frame = new Frame(new Mat(16, 32, MatType.CV_8UC3, new Scalar(10, 20, 30)), Night, 0, Camera))
        {
            Assert.Equal(OfferResult.Queued, recorder.Offer(frame));
        }

        await recorder.StopAsync();
        var file = Assert.Single(Directory.GetFiles(ContinuousFolder(new DateOnly(2026, 12, 14))));
        Assert.True(ContinuousRecorder.IsJpeg(await File.ReadAllBytesAsync(file)));
        Assert.Equal(1, recorder.Stats.ReencodedFrames);
        Assert.Equal(0, recorder.Stats.PassthroughFrames);
    }

    [Fact]
    public async Task Disk_guard_stops_recording_cleanly()
    {
        var disk = new FakeDisk(5L << 30);
        var recorder = Create(fps: 0, disk: disk, minFreeGb: 1);
        using (var f0 = EncodedFrame(Night, 0))
        using (var f1 = EncodedFrame(Night.AddSeconds(1), 1))
        {
            recorder.Offer(f0);
            recorder.Offer(f1);
        }

        await WaitFor(() => recorder.Stats.FramesWritten == 2);
        disk.FreeBytes = 512L << 20; // 0.5 GB
        using (var f2 = EncodedFrame(Night.AddSeconds(2), 2))
        {
            recorder.Offer(f2);
        }

        await WaitFor(() => recorder.Stats.State == RecorderState.DiskFull);
        using (var f3 = EncodedFrame(Night.AddSeconds(3), 3))
        {
            Assert.Equal(OfferResult.NotRecording, recorder.Offer(f3));
        }

        await recorder.StopAsync();
        Assert.Equal(RecorderState.DiskFull, recorder.Stats.State);
        Assert.Equal(2, Directory.GetFiles(ContinuousFolder(new DateOnly(2026, 12, 14))).Length);
        var logs = LogsFolder(new DateOnly(2026, 12, 14));
        var info = await RecordingSessionInfo.ReadAsync(Path.Combine(logs, "recording_20261214_200000.json"));
        Assert.Equal("disk-full", info.StopReason);
        Assert.Equal(2, info.FramesWritten);
        Assert.Contains("Disk guard", await File.ReadAllTextAsync(Path.Combine(logs, info.LogFile!)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Full_write_queue_drops_and_counts_frames_without_blocking()
    {
        var disk = new FakeDisk(100L << 30) { Gate = new ManualResetEventSlim(false) };
        var recorder = Create(fps: 0, disk: disk, queue: 3);
        var messages = new List<string>();
        recorder.Message += (_, e) => { lock (messages) { messages.Add(e.Message); } };

        var results = new List<OfferResult>();
        for (var i = 0; i < 10; i++)
        {
            using var frame = EncodedFrame(Night.AddSeconds(i), i);
            results.Add(recorder.Offer(frame)); // must return at once although the "disk" is stalled
        }

        Assert.Equal(3, results.Count(r => r == OfferResult.Queued));
        Assert.Equal(7, results.Count(r => r == OfferResult.DroppedQueueFull));
        Assert.Equal(7, recorder.Stats.FramesDropped);

        disk.Gate.Set();
        await recorder.StopAsync();
        Assert.Equal(3, recorder.Stats.FramesWritten);
        lock (messages)
        {
            Assert.Contains(messages, m => m.Contains("Write queue full", StringComparison.Ordinal));
        }

        var logs = LogsFolder(new DateOnly(2026, 12, 14));
        var info = await RecordingSessionInfo.ReadAsync(Path.Combine(logs, "recording_20261214_200000.json"));
        Assert.Equal(7, info.FramesDropped);
        Assert.Contains("Write queue full", await File.ReadAllTextAsync(Path.Combine(logs, info.LogFile!)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Schedule_skips_daytime_frames_and_closes_the_session_at_dawn()
    {
        var recorder = Create(fps: 0, schedule: new SunBelowSchedule(52.5, -1.5));
        var dusk = new DateTimeOffset(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);
        using (var day = EncodedFrame(dusk, 0))
        {
            Assert.Equal(OfferResult.OutsideSchedule, recorder.Offer(day));
        }

        using (var night = EncodedFrame(Night, 1))
        {
            Assert.Equal(OfferResult.Queued, recorder.Offer(night));
        }

        using (var morning = EncodedFrame(new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero), 2))
        {
            Assert.Equal(OfferResult.OutsideSchedule, recorder.Offer(morning));
        }

        await WaitFor(() => recorder.Stats.State == RecorderState.Waiting);
        await recorder.StopAsync();

        Assert.Equal(1, recorder.Stats.FramesWritten);
        Assert.Equal(2, recorder.Stats.FramesOutsideSchedule);
        var info = await RecordingSessionInfo.ReadAsync(Path.Combine(LogsFolder(new DateOnly(2026, 12, 14)), "recording_20261214_200000.json"));
        Assert.Equal("schedule ended", info.StopReason);
        Assert.StartsWith("Sun below -12° at 52.5", info.Schedule, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_frames_in_the_same_millisecond_get_distinct_names()
    {
        var recorder = Create(fps: 0);
        using (var a = EncodedFrame(Night, 0))
        using (var b = EncodedFrame(Night, 1))
        {
            recorder.Offer(a);
            recorder.Offer(b);
        }

        await recorder.StopAsync();
        var names = Directory.GetFiles(ContinuousFolder(new DateOnly(2026, 12, 14))).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["frame_20261214_200000_000.jpg", "frame_20261214_200000_000_1.jpg"], names);
    }

    [Fact]
    public async Task Coverage_and_gaps_show_missing_time()
    {
        // Exposure 0 (≈0.46 s) at the measured 2.13 fps, with frame 5 missing (e.g. dropped upstream).
        var recorder = Create(fps: 0);
        for (var i = 0; i < 10; i++)
        {
            if (i == 5)
            {
                continue;
            }

            using var frame = EncodedFrame(Night.AddSeconds(i * 0.467), i);
            recorder.Offer(frame);
        }

        await recorder.StopAsync();
        var logs = LogsFolder(new DateOnly(2026, 12, 14));
        var info = await RecordingSessionInfo.ReadAsync(Path.Combine(logs, "recording_20261214_200000.json"));
        Assert.Equal(1, info.Gaps);
        Assert.Equal(0.467 * 2 - 0.4601, info.LargestGapSeconds, 2);
        Assert.InRange(info.Coverage!.Value, 0.85, 0.9); // 9 frames of 0.46 s over 4.2 s
        var csv = await File.ReadAllLinesAsync(Path.Combine(logs, info.CsvFile!));
        Assert.Single(csv.Skip(1), l => l.Split(',')[^1].Length > 0);
        Assert.Contains("Gap: 0.934 s", await File.ReadAllTextAsync(Path.Combine(logs, info.LogFile!)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Decimating_halves_the_coverage_at_the_longest_exposure()
    {
        var recorder = Create(fps: 1);
        for (var i = 0; i < 64; i++)
        {
            using var frame = EncodedFrame(Night.AddSeconds(i * 0.467), i);
            recorder.Offer(frame);
        }

        await recorder.StopAsync();
        var info = await RecordingSessionInfo.ReadAsync(Path.Combine(LogsFolder(new DateOnly(2026, 12, 14)), "recording_20261214_200000.json"));
        Assert.InRange(info.Coverage!.Value, 0.42, 0.5);
        Assert.Equal(0, info.Gaps); // 1 s spacing is what was asked for
    }

    [Fact]
    public async Task Auto_exposure_leaves_coverage_unknown()
    {
        var recorder = Create(fps: 0);
        var auto = Camera with { AutoExposure = true, Exposure = null };
        for (var i = 0; i < 3; i++)
        {
            using var frame = Frame.FromEncoded(RecorderTestData.Jpeg(32, 16, 1), Night.AddSeconds(i * 0.1), i, auto);
            recorder.Offer(frame);
        }

        await recorder.StopAsync();
        var info = await RecordingSessionInfo.ReadAsync(Path.Combine(LogsFolder(new DateOnly(2026, 12, 14)), "recording_20261214_200000.json"));
        Assert.Null(info.Coverage);
        Assert.Equal(3, info.FramesWithUnknownExposure);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the recorder.");
            await Task.Delay(10);
        }
    }

    private sealed class FakeDisk(long freeBytes) : IDiskSpaceProvider
    {
        public long FreeBytes { get; set; } = freeBytes;

        public ManualResetEventSlim? Gate { get; init; }

        public long? GetAvailableFreeBytes(string path)
        {
            Gate?.Wait(TimeSpan.FromSeconds(10));
            return FreeBytes;
        }
    }
}

internal static class RecorderTestData
{
    public static byte[] Jpeg(int width, int height, byte value)
    {
        using var mat = new Mat(height, width, MatType.CV_8UC3, new Scalar(value, 255 - value, value / 2));
        Cv2.ImEncode(".jpg", mat, out var bytes);
        return bytes;
    }
}
