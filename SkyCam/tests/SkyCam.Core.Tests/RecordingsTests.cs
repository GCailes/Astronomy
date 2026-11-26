using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using OpenCvSharp;
using SkyCam.Core.Recording;
using SkyCam.Core.Recordings;
using SkyCam.Core.Storage;

namespace SkyCam.Core.Tests;

/// <summary>Builds recording trees on disk for the viewer-side tests.</summary>
internal static class RecordingTree
{
    public static readonly CameraSettings Camera = new()
    {
        Width = 32, Height = 16, FourCC = "MJPG", AutoExposure = false, Exposure = 0, Gain = 200, Backend = "test",
    };

    public static string NightFolder(string root, DateOnly night) =>
        Path.Combine(root, night.Year.ToString(CultureInfo.InvariantCulture), night.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    /// <summary>Records frames at the given offsets (seconds from <paramref name="start"/>) with the real recorder.</summary>
    public static async Task<RecorderStats> RecordAsync(string root, DateTimeOffset start, IEnumerable<double> offsets, CameraSettings? camera = null)
    {
        var time = new FakeTimeProvider(start);
        await using var recorder = new ContinuousRecorder(
            new RecorderOptions
            {
                Root = root,
                MinFreeGb = 0,
                Source = new SourceInfo("Test camera", "webcam"),
                Software = new SoftwareInfo("SkyCam.Tests", "1.0"),
            },
            time,
            new FixedDisk());
        var sequence = 0;
        foreach (var offset in offsets)
        {
            var t = start + TimeSpan.FromSeconds(offset);
            time.SetUtcNow(t);
            using var frame = Frame.FromEncoded(RecorderTestData.Jpeg(32, 16, (byte)(sequence * 7 % 250)), t, sequence++, camera ?? Camera);
            recorder.Offer(frame);
        }

        await recorder.StopAsync();
        return recorder.Stats;
    }

    /// <summary>Writes a JPEG file named after <paramref name="t"/> in <paramref name="folder"/>.</summary>
    public static string WriteFrame(string folder, DateTimeOffset t, byte value = 80)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, RecordingLayout.ContinuousFrameFileName(t));
        File.WriteAllBytes(path, RecorderTestData.Jpeg(32, 16, value));
        return path;
    }

    public static FrameEntry Entry(DateTimeOffset t, double? exposureSeconds = null, long? bytes = 100) =>
        new() { TimestampUtc = t, Path = RecordingLayout.ContinuousFrameFileName(t), ExposureSeconds = exposureSeconds, Bytes = bytes };

    private sealed class FixedDisk : IDiskSpaceProvider
    {
        public long? GetAvailableFreeBytes(string path) => 500L << 30;
    }
}

public sealed class RecordingIndexTests : IDisposable
{
    private static readonly DateTimeOffset Evening = new(2026, 12, 14, 20, 0, 0, TimeSpan.Zero);
    private readonly TempImageFolder _root = new();

    public void Dispose() => _root.Dispose();

    [Fact]
    public async Task Finds_a_recorded_session_and_agrees_with_the_recorders_sidecar()
    {
        // ~2.1 fps at exposure 0 (0.46 s), with one 3 s hole after frame 10.
        var offsets = Enumerable.Range(0, 10).Select(i => i * 0.47)
            .Concat(Enumerable.Range(0, 10).Select(i => 7.7 + (i * 0.47)))
            .ToList();
        await RecordingTree.RecordAsync(_root.Path, Evening, offsets);

        var nights = RecordingIndex.Scan(_root.Path);
        var night = Assert.Single(nights);
        Assert.Equal(new DateOnly(2026, 12, 14), night.Date);
        var session = Assert.Single(night.Sessions);
        Assert.Equal(RecordingSessionKind.Recorded, session.Kind);
        Assert.Equal("20261214_200000", session.Id);
        Assert.False(session.IsOpen);
        Assert.Equal(20, session.FrameCount);
        Assert.Equal(0, session.Exposure);
        Assert.Equal(200, session.Gain);
        Assert.Equal("continuous", session.FolderKind);
        Assert.True(File.Exists(session.CsvPath));

        var index = RecordingIndex.LoadFrames(session);
        Assert.Equal(20, index.Count);
        Assert.Equal(session.Bytes, index.TotalBytes);
        Assert.All(index.Frames, f => Assert.True(File.Exists(f.Path)));
        Assert.All(index.Frames, f => Assert.Equal(200, f.Gain));
        Assert.Equal(Evening, index.FirstUtc);

        // Same gap and coverage maths as the recorder.
        Assert.Equal(session.Gaps, index.Gaps.Count);
        Assert.Equal(9, Assert.Single(index.Gaps).AfterIndex);
        // The CSV keeps times to the millisecond, so allow a millisecond or so per interval.
        Assert.InRange(index.GapTotal.TotalSeconds, session.Info!.GapSecondsTotal - 0.002, session.Info.GapSecondsTotal + 0.002);
        Assert.InRange(index.Coverage!.Value, session.Coverage!.Value - 0.001, session.Coverage.Value + 0.001);
    }

    [Fact]
    public async Task Scans_nights_and_lists_images_no_sidecar_accounts_for()
    {
        await RecordingTree.RecordAsync(_root.Path, Evening, [0, 0.5, 1.0]);

        var night1 = RecordingTree.NightFolder(_root.Path, new DateOnly(2026, 12, 14));
        var night2 = RecordingTree.NightFolder(_root.Path, new DateOnly(2026, 12, 15));

        // Night 1: two event stills, and a continuous frame from long after the session (another program).
        RecordingTree.WriteFrame(Path.Combine(night1, "events"), Evening.AddHours(1));
        RecordingTree.WriteFrame(Path.Combine(night1, "events"), Evening.AddHours(1).AddSeconds(1));
        RecordingTree.WriteFrame(Path.Combine(night1, "continuous"), Evening.AddHours(2));

        // Night 2: only loose frames, plus a temp file the recorder would still be writing.
        var t2 = Evening.AddDays(1);
        RecordingTree.WriteFrame(Path.Combine(night2, "continuous"), t2);
        RecordingTree.WriteFrame(Path.Combine(night2, "continuous"), t2.AddSeconds(1));
        File.WriteAllBytes(Path.Combine(night2, "continuous", "frame_20261215_200002_000.jpg.tmp"), [0xFF, 0xD8]);

        // Noise that isn't a night.
        Directory.CreateDirectory(Path.Combine(_root.Path, "2026", "notes"));
        Directory.CreateDirectory(Path.Combine(_root.Path, "exports"));

        var nights = RecordingIndex.Scan(_root.Path);
        Assert.Equal([new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 15)], nights.Select(n => n.Date));

        var first = nights[0].Sessions;
        Assert.Equal(3, first.Count);
        var recorded = Assert.Single(first, s => s.Kind == RecordingSessionKind.Recorded);
        Assert.Equal(3, recorded.FrameCount);
        var looseContinuous = Assert.Single(first, s => s.Kind == RecordingSessionKind.Unindexed && s.FolderKind == "continuous");
        Assert.Equal(1, looseContinuous.FrameCount);
        Assert.Equal(Evening.AddHours(2), looseContinuous.FirstFrameUtc);
        var events = Assert.Single(first, s => s.FolderKind == "events");
        Assert.Equal(2, events.FrameCount);
        Assert.Equal(2, RecordingIndex.LoadFrames(events).Count);

        var second = Assert.Single(nights[1].Sessions);
        Assert.Equal(RecordingSessionKind.Unindexed, second.Kind);
        Assert.Equal(2, second.FrameCount); // the .tmp file is not a frame
        Assert.Equal(t2, second.FirstFrameUtc);
        Assert.Equal(t2.AddSeconds(1), second.LastFrameUtc);

        // The recorded session's frames come from its CSV, not the stray continuous frame.
        Assert.Equal(3, RecordingIndex.LoadFrames(recorded).Count);

        // The root may also be a year or a single night folder.
        Assert.Equal(2, RecordingIndex.FindNightFolders(Path.Combine(_root.Path, "2026")).Count);
        Assert.Single(RecordingIndex.FindNightFolders(night2));
        Assert.Empty(RecordingIndex.Scan(Path.Combine(_root.Path, "missing")));
    }

    [Fact]
    public async Task Frame_names_truncated_to_the_millisecond_still_belong_to_their_session()
    {
        // The sidecar keeps ticks (20:00:00.0004) but the file name only 20:00:00.000.
        await RecordingTree.RecordAsync(_root.Path, Evening.AddTicks(4_000), [0, 0.4704, 0.9409]);

        var session = Assert.Single(Assert.Single(RecordingIndex.Scan(_root.Path)).Sessions);
        Assert.Equal(RecordingSessionKind.Recorded, session.Kind);
        Assert.Equal(3, RecordingIndex.LoadFrames(session).Count);
    }

    [Fact]
    public void A_just_started_session_claims_its_frames_before_the_sidecar_names_the_first_one()
    {
        // The recorder writes the first sidecar when the session opens, before any frame is written.
        var night = RecordingTree.NightFolder(_root.Path, new DateOnly(2026, 12, 14));
        var logs = Path.Combine(night, "logs");
        Directory.CreateDirectory(logs);
        var info = new RecordingSessionInfo
        {
            SessionId = "20261214_200000",
            StartedUtc = Evening,
            Source = new SourceInfo("cam", "webcam"),
            Software = new SoftwareInfo("t", "1"),
            Folders = [Path.Combine(night, "continuous")],
        };
        File.WriteAllText(Path.Combine(logs, "recording_20261214_200000.json"), JsonSerializer.Serialize(info, SidecarJson.Options));
        RecordingTree.WriteFrame(Path.Combine(night, "continuous"), Evening);
        RecordingTree.WriteFrame(Path.Combine(night, "continuous"), Evening.AddSeconds(0.5));

        var session = Assert.Single(Assert.Single(RecordingIndex.Scan(_root.Path)).Sessions);
        Assert.True(session.IsOpen);
        Assert.Null(session.FirstFrameUtc);
        Assert.Equal(2, RecordingIndex.LoadFrames(session).Count); // no CSV yet: from the folder
    }

    [Fact]
    public async Task Opens_a_session_from_its_sidecar_csv_or_folder()
    {
        await RecordingTree.RecordAsync(_root.Path, Evening, [0, 0.5, 1.0, 1.5]);
        var logs = Path.Combine(RecordingTree.NightFolder(_root.Path, new DateOnly(2026, 12, 14)), "logs");
        var sidecar = Directory.GetFiles(logs, "*.json").Single();

        var fromJson = RecordingIndex.OpenPath(sidecar)!;
        var fromCsv = RecordingIndex.OpenPath(Path.ChangeExtension(sidecar, ".csv"))!;
        Assert.Equal("20261214_200000", fromJson.Id);
        Assert.Equal(fromJson.Id, fromCsv.Id);
        Assert.Equal(new DateOnly(2026, 12, 14), fromJson.Night);
        Assert.Equal(4, RecordingIndex.LoadFrames(fromCsv).Count);

        var folder = RecordingIndex.OpenPath(fromJson.Folders[0])!;
        Assert.Equal(RecordingSessionKind.Unindexed, folder.Kind);
        Assert.Equal(4, RecordingIndex.LoadFrames(folder).Count);

        Assert.Null(RecordingIndex.OpenPath(Path.Combine(_root.Path, "nothing-here")));
    }

    [Fact]
    public async Task Finds_folders_again_when_the_root_has_moved()
    {
        var original = Path.Combine(_root.Path, "old");
        await RecordingTree.RecordAsync(original, Evening, [0, 0.5, 1.0]);
        var moved = Path.Combine(_root.Path, "new");
        Directory.Move(original, moved);

        var session = Assert.Single(Assert.Single(RecordingIndex.Scan(moved)).Sessions);
        Assert.StartsWith(moved, session.Folders[0], StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, RecordingIndex.LoadFrames(session).Count);
    }

    [Fact]
    public async Task Newest_session_prefers_the_latest_night_and_start()
    {
        await RecordingTree.RecordAsync(_root.Path, Evening, [0, 0.5]);
        await RecordingTree.RecordAsync(_root.Path, Evening.AddHours(3), [0, 0.5]);
        await RecordingTree.RecordAsync(_root.Path, Evening.AddDays(1), [0, 0.5, 1]);

        var newest = RecordingIndex.FindNewestSession(_root.Path)!;
        Assert.Equal("20261215_200000", newest.Id);
        Assert.Null(RecordingIndex.FindNewestSession(Path.Combine(_root.Path, "none")));
    }
}

public sealed class SessionFileParsingTests : IDisposable
{
    private readonly TempImageFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Csv_columns_are_found_by_name_and_bad_lines_are_skipped()
    {
        const string text = "﻿file,timestamp_utc,bytes,exposure,gain,auto_exposure,exposure_s,gap_ms,extra\r\n"
            + "frame_20261214_200000_000.jpg,2026-12-14T20:00:00.000Z,331000,0,200,0,0.46,,x\r\n"
            + "this line is broken\r\n"
            + "frame_20261214_200000_470.jpg,2026-12-14T20:00:00.470Z,,,,,,1234.5,y\r\n"
            + "\r\n";

        var records = SessionCsvParser.ParseAll(text, out var skipped);

        Assert.Equal(1, skipped);
        Assert.Equal(2, records.Count);
        var a = records[0];
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 20, 0, 0, TimeSpan.Zero), a.TimestampUtc);
        Assert.Equal("frame_20261214_200000_000.jpg", a.File);
        Assert.Equal(331000, a.Bytes);
        Assert.Equal(0, a.Exposure);
        Assert.Equal(200, a.Gain);
        Assert.False(a.AutoExposure);
        Assert.Equal(0.46, a.ExposureSeconds);
        Assert.Null(a.GapMs);
        var b = records[1];
        Assert.Equal(470, b.TimestampUtc.Millisecond);
        Assert.Null(b.Bytes);
        Assert.Null(b.Exposure);
        Assert.Null(b.AutoExposure);
        Assert.Equal(1234.5, b.GapMs);
    }

    [Fact]
    public void Csv_without_the_required_columns_gives_nothing()
    {
        var records = SessionCsvParser.ParseAll("a,b,c\n1,2,3\n", out var skipped);
        Assert.Empty(records);
        Assert.Equal(2, skipped);
    }

    [Fact]
    public void Csv_tail_returns_only_complete_lines_and_survives_truncation()
    {
        var path = Path.Combine(_folder.Path, "recording.csv");
        File.WriteAllText(path, "timestamp_utc,file,bytes\n2026-12-14T20:00:00.000Z,a.jpg,1\n2026-12-14T20:00:");
        var tail = new SessionCsvTail(path);

        var first = tail.ReadNew();
        Assert.Equal("a.jpg", Assert.Single(first).File);

        // The rest of the partial line arrives, plus a new one.
        File.AppendAllText(path, "00.500Z,b.jpg,2\n2026-12-14T20:00:01.000Z,c.jpg,3\n");
        Assert.Equal(["b.jpg", "c.jpg"], tail.ReadNew().Select(r => r.File));
        Assert.Empty(tail.ReadNew());

        // Replaced by a shorter file: read again from the start.
        File.WriteAllText(path, "timestamp_utc,file\n2026-12-14T21:00:00.000Z,d.jpg\n");
        Assert.Equal("d.jpg", Assert.Single(tail.ReadNew()).File);

        // A missing file is not an error.
        Assert.Empty(new SessionCsvTail(Path.Combine(_folder.Path, "none.csv")).ReadNew());
    }

    [Fact]
    public void Csv_tail_reads_while_a_writer_holds_the_file_open()
    {
        var path = Path.Combine(_folder.Path, "live.csv");
        using var writer = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
        writer.WriteLine("timestamp_utc,file");
        writer.WriteLine("2026-12-14T20:00:00.000Z,a.jpg");
        writer.Flush();

        var tail = new SessionCsvTail(path);
        Assert.Single(tail.ReadNew());

        writer.WriteLine("2026-12-14T20:00:00.500Z,b.jpg");
        writer.Flush();
        Assert.Equal("b.jpg", Assert.Single(tail.ReadNew()).File);
    }

    [Fact]
    public void Sidecar_reading_tolerates_partial_and_foreign_files()
    {
        var good = Path.Combine(_folder.Path, "recording_good.json");
        var info = new RecordingSessionInfo
        {
            SessionId = "20261214_200000",
            StartedUtc = new DateTimeOffset(2026, 12, 14, 20, 0, 0, TimeSpan.Zero),
            Source = new SourceInfo("cam", "webcam"),
            Software = new SoftwareInfo("t", "1"),
            FramesWritten = 42,
            Coverage = 0.976,
            Gaps = 2,
            CameraLatest = RecordingTree.Camera,
        };
        File.WriteAllText(good, JsonSerializer.Serialize(info, SidecarJson.Options));

        var read = RecordingIndex.ReadSidecar(good)!;
        Assert.Equal(42, read.FramesWritten);
        Assert.Equal(0.976, read.Coverage);
        Assert.Equal(200, read.CameraLatest!.Gain);

        var partial = Path.Combine(_folder.Path, "recording_partial.json");
        File.WriteAllText(partial, File.ReadAllText(good)[..40]);
        Assert.Null(RecordingIndex.ReadSidecar(partial));

        var foreign = Path.Combine(_folder.Path, "recording_foreign.json");
        File.WriteAllText(foreign, "{\"hello\": 1}");
        Assert.Null(RecordingIndex.ReadSidecar(foreign));
        Assert.Null(RecordingIndex.ReadSidecar(Path.Combine(_folder.Path, "missing.json")));
    }

    [Fact]
    public void Shared_reads_never_block_the_writer_renaming_or_deleting()
    {
        var path = Path.Combine(_folder.Path, "frame.jpg");
        File.WriteAllBytes(path, RecorderTestData.Jpeg(8, 8, 1));
        var moved = path + ".moved";
        using (SharedFile.OpenRead(path))
        {
            // While the viewer has it open, a writer can still append to it, rename it and delete it.
            using (var append = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            {
                append.Write([0, 0]);
            }

            File.Move(path, moved);
            File.Delete(moved);
        }

        Assert.False(File.Exists(path));
        Assert.False(File.Exists(moved));
        Assert.Null(SharedFile.TryReadAllBytes(path));
    }

    [Fact]
    public void Jpeg_completeness_needs_the_end_marker()
    {
        var jpeg = RecorderTestData.Jpeg(16, 16, 100);
        Assert.True(SharedFile.IsCompleteJpeg(jpeg));
        Assert.False(SharedFile.IsCompleteJpeg(jpeg.AsSpan(0, jpeg.Length / 2)));
        Assert.False(SharedFile.IsCompleteJpeg([0x89, 0x50, 0x4E, 0x47, 0, 0]));
        Assert.True(SharedFile.IsCompleteJpeg([.. jpeg, 0, 0, 0, 0])); // zero padding after the end marker
    }
}

public sealed class FrameIndexTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 20, 0, 0, TimeSpan.Zero);

    private static FrameIndex Build(IEnumerable<double> offsets, double? exposure = 0.5, FrameIndexOptions? options = null) =>
        FrameIndex.Create(offsets.Select(o => RecordingTree.Entry(T0.AddSeconds(o), exposure)), options);

    [Fact]
    public void Gaps_and_coverage_follow_the_recorders_rule()
    {
        // 0.5 s exposures every 0.5 s, except one 2 s interval (1.5 s missing) and one 0.7 s interval (under 1.5×).
        var index = Build([0, 0.5, 1.0, 3.0, 3.5, 4.2, 4.7]);

        var gap = Assert.Single(index.Gaps);
        Assert.Equal(2, gap.AfterIndex);
        Assert.Equal(T0.AddSeconds(1.5), gap.StartUtc);
        Assert.Equal(T0.AddSeconds(3.0), gap.EndUtc);
        Assert.Equal(TimeSpan.FromSeconds(1.5), gap.Missing);
        Assert.Equal(TimeSpan.FromSeconds(2), gap.Interval);
        Assert.Equal(TimeSpan.FromSeconds(1.5), index.GapTotal);
        Assert.Equal(TimeSpan.FromSeconds(1.5), index.LargestGap);

        // Coverage: six intervals, each covered for min(0.5, interval) = 0.5 s, over 4.7 s.
        Assert.Equal(3.0 / 4.7, index.Coverage!.Value, 6);
        Assert.Equal(T0.AddSeconds(5.2), index.EndUtc); // last frame + its exposure
        Assert.Equal(TimeSpan.FromSeconds(5.2), index.Duration);
        Assert.Equal(TimeSpan.FromSeconds(0.5), index.MedianInterval);
        Assert.Equal(700, index.TotalBytes);
    }

    [Fact]
    public void Unknown_exposure_uses_the_median_interval_and_leaves_coverage_unknown()
    {
        var index = Build([0, 1, 2, 3, 6, 7, 8], exposure: null);
        Assert.Null(index.Coverage);
        var gap = Assert.Single(index.Gaps);
        Assert.Equal(TimeSpan.FromSeconds(2), gap.Missing); // 3 s interval − 1 s median
    }

    [Fact]
    public void Minimum_interval_raises_the_expected_spacing()
    {
        // Decimated to 1 fps from 0.1 s exposures: 1 s spacing is not a gap; 2 s is.
        var options = new FrameIndexOptions { MinimumInterval = TimeSpan.FromSeconds(1) };
        var index = Build([0, 1, 2, 4], exposure: 0.1, options);
        var gap = Assert.Single(index.Gaps);
        Assert.Equal(TimeSpan.FromSeconds(1), gap.Missing);
        Assert.Equal(0.3 / 4, index.Coverage!.Value, 6);
    }

    [Fact]
    public void Time_to_frame_lookup()
    {
        var index = Build([0, 0.5, 1.0, 3.0, 3.5]);

        Assert.Equal(0, index.IndexAt(T0.AddSeconds(-10))); // before the start: the first frame
        Assert.Equal(0, index.IndexAt(T0));
        Assert.Equal(0, index.IndexAt(T0.AddSeconds(0.49)));
        Assert.Equal(1, index.IndexAt(T0.AddSeconds(0.5)));
        Assert.Equal(2, index.IndexAt(T0.AddSeconds(2.0))); // in the gap: the frame before it
        Assert.Equal(4, index.IndexAt(T0.AddHours(1))); // after the end: the last frame

        Assert.Equal(1, index.NearestIndex(T0.AddSeconds(0.7)));
        Assert.Equal(2, index.NearestIndex(T0.AddSeconds(1.9)));
        Assert.Equal(3, index.NearestIndex(T0.AddSeconds(2.1)));

        Assert.NotNull(index.GapAt(T0.AddSeconds(2.0)));
        Assert.Null(index.GapAt(T0.AddSeconds(0.7)));
        Assert.Null(index.GapAt(T0.AddSeconds(3.2)));

        Assert.Equal((1, 3), index.RangeIndices(T0.AddSeconds(0.5), T0.AddSeconds(3.0)));
        Assert.Equal((1, 2), index.RangeIndices(T0.AddSeconds(0.2), T0.AddSeconds(2.9)));
        Assert.Equal((0, -1), index.RangeIndices(T0.AddSeconds(1.1), T0.AddSeconds(2.9))); // only the gap
        Assert.Equal(3, index.Range(T0.AddSeconds(0.5), T0.AddSeconds(3.0)).Count);
        Assert.Empty(index.Range(T0.AddSeconds(3), T0.AddSeconds(1)));
    }

    [Fact]
    public void Frames_sharing_a_timestamp_and_empty_indexes()
    {
        var t = T0.AddSeconds(1);
        var index = FrameIndex.Create(
        [
            RecordingTree.Entry(T0),
            new FrameEntry { TimestampUtc = t, Path = "b.jpg" },
            new FrameEntry { TimestampUtc = t, Path = "a.jpg" },
            new FrameEntry { TimestampUtc = t, Path = "a.jpg" }, // the same file twice
        ]);

        Assert.Equal(3, index.Count);
        Assert.Equal("a.jpg", index[1].Path);
        Assert.Equal(2, index.IndexAt(t));
        Assert.Equal((1, 2), index.RangeIndices(t, t));

        Assert.Equal(-1, FrameIndex.Empty.IndexAt(T0));
        Assert.Equal(-1, FrameIndex.Empty.NearestIndex(T0));
        Assert.Empty(FrameIndex.Empty.Gaps);
        Assert.Equal(TimeSpan.Zero, FrameIndex.Empty.Duration);
        Assert.Null(FrameIndex.Empty.Coverage);
    }

    [Fact]
    public void Appending_keeps_order_and_reanalyses()
    {
        var index = Build([0, 0.5]);
        var more = index.Append([RecordingTree.Entry(T0.AddSeconds(3), 0.5), RecordingTree.Entry(T0.AddSeconds(1), 0.5)]);
        Assert.Equal(2, index.Count);
        Assert.Equal(4, more.Count);
        Assert.Equal(T0.AddSeconds(1), more[2].TimestampUtc);
        Assert.Single(more.Gaps);
    }
}

public sealed class MaxPixelCompositeTests : IDisposable
{
    private readonly TempImageFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static Mat Dark(int x, int y, byte value)
    {
        var mat = new Mat(8, 8, MatType.CV_8UC3, new Scalar(10, 10, 10));
        mat.Set(y, x, new Vec3b(value, value, value));
        return mat;
    }

    [Fact]
    public void Keeps_the_brightest_value_of_every_pixel()
    {
        using var composite = new MaxPixelComposite();
        using (var a = Dark(1, 1, 200))
        using (var b = Dark(5, 2, 150))
        using (var c = Dark(1, 1, 90))
        using (var wrong = new Mat(4, 4, MatType.CV_8UC3, Scalar.All(255)))
        {
            Assert.True(composite.Add(a));
            Assert.True(composite.Add(b));
            Assert.True(composite.Add(c));
            Assert.False(composite.Add(wrong));
        }

        Assert.Equal(3, composite.FrameCount);
        Assert.Equal(1, composite.Mismatched);
        var image = composite.Image!;
        Assert.Equal(200, image.At<Vec3b>(1, 1).Item0);
        Assert.Equal(150, image.At<Vec3b>(2, 5).Item1);
        Assert.Equal(10, image.At<Vec3b>(7, 7).Item2);
    }

    [Fact]
    public async Task Builds_from_files_in_parallel_and_saves_png_with_sidecar()
    {
        var t0 = new DateTimeOffset(2026, 12, 14, 20, 0, 0, TimeSpan.Zero);
        var frames = new List<FrameEntry>();
        for (var i = 0; i < 12; i++)
        {
            using var mat = Dark(i % 8, i / 8, (byte)(100 + i));
            var path = Path.Combine(_folder.Path, RecordingLayout.ContinuousFrameFileName(t0.AddSeconds(i), ".png")); // lossless, so values are exact
            Cv2.ImWrite(path, mat);
            frames.Add(new FrameEntry { TimestampUtc = t0.AddSeconds(i), Path = path });
        }

        frames.Add(new FrameEntry { TimestampUtc = t0.AddSeconds(20), Path = Path.Combine(_folder.Path, "missing.jpg") });
        var broken = Path.Combine(_folder.Path, "broken.jpg");
        File.WriteAllBytes(broken, [0xFF, 0xD8, 1, 2, 3]);
        frames.Add(new FrameEntry { TimestampUtc = t0.AddSeconds(21), Path = broken });

        var reports = 0;
        using var result = MaxPixelComposite.Build(frames, new SynchronousProgress(() => Interlocked.Increment(ref reports)), maxParallelism: 3);

        Assert.Equal(12, result.FramesUsed);
        Assert.Equal(2, result.FramesUnreadable);
        Assert.Equal(0, result.FramesMismatched);
        Assert.Equal(frames.Count, reports);
        for (var i = 0; i < 12; i++)
        {
            Assert.Equal(100 + i, result.Image!.At<Vec3b>(i / 8, i % 8).Item0);
        }

        var png = Path.Combine(_folder.Path, "out", "composite.png");
        var sidecar = await MaxPixelComposite.SaveAsync(
            result.Image!,
            png,
            new CompositeInfo
            {
                CreatedUtc = t0,
                FromUtc = t0,
                ToUtc = t0.AddSeconds(30),
                FramesUsed = result.FramesUsed,
                FramesUnreadable = result.FramesUnreadable,
                Width = 8,
                Height = 8,
                Software = new SoftwareInfo("t", "1"),
            });

        Assert.Equal(png + ".json", sidecar);
        using var reread = Cv2.ImRead(png, ImreadModes.Color);
        Assert.Equal(111, reread.At<Vec3b>(1, 3).Item0);
        using var json = JsonDocument.Parse(File.ReadAllText(sidecar));
        Assert.Equal("composite.png", json.RootElement.GetProperty("product").GetString());
        Assert.Equal("max-pixel composite", json.RootElement.GetProperty("kind").GetString());
        Assert.Equal(12, json.RootElement.GetProperty("framesUsed").GetInt32());
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(png)!, "*.tmp*"));
    }

    [Fact]
    public void Cancelling_stops_the_build()
    {
        var frames = Enumerable.Range(0, 50)
            .Select(i => new FrameEntry { TimestampUtc = DateTimeOffset.UnixEpoch.AddSeconds(i), Path = "nothing.jpg" })
            .ToList();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => MaxPixelComposite.Build(frames, ct: cts.Token));
    }

    [Fact]
    public void Statistics_measure_grey_mean_and_sigma()
    {
        using var flat = new Mat(4, 4, MatType.CV_8UC1, Scalar.All(50));
        var s = ImageStatistics.Measure(flat);
        Assert.Equal(50, s.Mean, 6);
        Assert.Equal(0, s.StdDev, 6);

        using var half = new Mat(2, 2, MatType.CV_8UC3, Scalar.All(0));
        half.Set(0, 0, new Vec3b(200, 200, 200));
        half.Set(0, 1, new Vec3b(200, 200, 200));
        var h = ImageStatistics.Measure(half);
        Assert.Equal(100, h.Mean, 1);
        Assert.Equal(100, h.StdDev, 1);
        Assert.Equal(2, h.Width);
    }

    [Fact]
    public void Reduced_decoding_halves_the_size()
    {
        var jpeg = RecorderTestData.Jpeg(64, 32, 120);
        using var full = FrameImaging.Decode(jpeg)!;
        using var half = FrameImaging.Decode(jpeg, 2)!;
        Assert.Equal(64, full.Width);
        Assert.Equal(32, half.Width);
        Assert.Null(FrameImaging.Decode([1, 2, 3]));
        Assert.Equal(2, FrameImaging.ReductionFor(3840, 1280));
        Assert.Equal(1, FrameImaging.ReductionFor(1920, 1280));
        Assert.Equal(8, FrameImaging.ReductionFor(100000, 10));
    }

    private sealed class SynchronousProgress(Action report) : IProgress<int>
    {
        public void Report(int value) => report();
    }
}

public sealed class SessionTailTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 20, 0, 0, TimeSpan.Zero);
    private readonly TempImageFolder _root = new();

    public void Dispose() => _root.Dispose();

    [Fact]
    public void Holds_back_a_partly_written_frame_until_it_is_complete()
    {
        var folder = Path.Combine(_root.Path, "2026", "2026-12-14", "continuous");
        RecordingTree.WriteFrame(folder, T0);
        var session = RecordingIndex.OpenPath(folder)!;
        var tail = new SessionTail(session);
        Assert.Single(tail.Poll().NewFrames);

        // A writer that writes in place (not temp + rename): half the file so far, still open for writing.
        var jpeg = RecorderTestData.Jpeg(32, 16, 99);
        var path = Path.Combine(folder, RecordingLayout.ContinuousFrameFileName(T0.AddSeconds(1)));
        using (var writer = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
        {
            writer.Write(jpeg, 0, jpeg.Length / 2);
            writer.Flush();

            var during = tail.Poll();
            Assert.Empty(during.NewFrames);
            Assert.Equal(1, tail.PendingIncomplete);

            writer.Write(jpeg, jpeg.Length / 2, jpeg.Length - (jpeg.Length / 2));
            writer.Flush();

            // Complete now, although the writer still has it open.
            var done = tail.Poll();
            Assert.Equal(path, Assert.Single(done.NewFrames).Path);
            Assert.Equal(0, tail.PendingIncomplete);
        }

        // The recorder's temp files are never frames.
        File.WriteAllBytes(Path.Combine(folder, RecordingLayout.ContinuousFrameFileName(T0.AddSeconds(2)) + ".tmp"), jpeg);
        Assert.Empty(tail.Poll().NewFrames);
    }

    [Fact]
    public async Task Follows_a_recorder_session_while_it_records()
    {
        var time = new FakeTimeProvider(T0);
        await using var recorder = new ContinuousRecorder(
            new RecorderOptions { Root = _root.Path, MinFreeGb = 0, SidecarInterval = TimeSpan.Zero },
            time,
            new NoDiskCheck());

        async Task OfferAsync(int i)
        {
            var t = T0.AddSeconds(i * 0.47);
            time.SetUtcNow(t);
            using var frame = Frame.FromEncoded(RecorderTestData.Jpeg(32, 16, (byte)i), t, i, RecordingTree.Camera);
            Assert.Equal(OfferResult.Queued, recorder.Offer(frame));
            await WaitFor(() => recorder.Stats.FramesWritten == i + 1);
        }

        for (var i = 0; i < 3; i++)
        {
            await OfferAsync(i);
        }

        // The viewer finds the open session and loads what is there so far.
        var session = RecordingIndex.FindNewestSession(_root.Path)!;
        Assert.True(session.IsOpen);
        var index = RecordingIndex.LoadFrames(session);
        Assert.Equal(3, index.Count);
        var tail = new SessionTail(session, index.Frames, sidecarInterval: TimeSpan.Zero);
        Assert.Empty(tail.Poll().NewFrames);

        for (var i = 3; i < 8; i++)
        {
            await OfferAsync(i);

            // Read every new frame while the recorder keeps writing.
            foreach (var frame in tail.Poll().NewFrames)
            {
                Assert.NotNull(SharedFile.TryReadCompleteJpeg(frame.Path));
                index = index.Append([frame]);
            }
        }

        Assert.Equal(8, index.Count);
        var update = tail.Poll();
        Assert.Equal(8, update.Sidecar!.FramesWritten);

        await recorder.StopAsync();
        Assert.Equal(0, recorder.Stats.WriteErrors);
        Assert.Equal(RecorderState.Stopped, recorder.Stats.State);
        Assert.NotNull(tail.Poll().Sidecar!.StoppedUtc);
        Assert.Equal(8, RecordingIndex.LoadFrames(session).Count);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    private sealed class NoDiskCheck : IDiskSpaceProvider
    {
        public long? GetAvailableFreeBytes(string path) => null;
    }
}
