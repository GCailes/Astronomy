using System.Globalization;
using System.Text.Json;
using OpenCvSharp;
using SkyCam.Core;
using SkyCam.Core.Pipeline;
using SkyCam.Core.Recording;
using SkyCam.Core.Storage;
using SkyCam.Simulation.Camera;
using SkyCam.Simulation.GroundTruth;

namespace SkyCam.Simulation.Scenarios;

/// <summary>Image format for frames written by the <see cref="HeadlessRunner"/>.</summary>
public enum FrameFormat
{
    /// <summary>JPEG; MJPEG camera frames are written byte-for-byte (passthrough), others at quality 95.</summary>
    Jpeg,

    /// <summary>Lossless PNG of the decoded frame (flat layout only).</summary>
    Png,
}

/// <summary>How the <see cref="HeadlessRunner"/> lays out what it writes.</summary>
public enum OutputLayout
{
    /// <summary>
    /// Everything in one folder: the frames, <c>groundtruth.jsonl</c> and <c>run.json</c>. The Viewer lists it as a
    /// "(no sidecar)" session.
    /// </summary>
    Flat,

    /// <summary>
    /// Exactly what recording in Live view (<c>SkyCam.App</c>) writes (the recorder's own code writes it): the output folder is a
    /// recordings root, frames go to <c>YYYY\YYYY-MM-DD\continuous</c> under the night's date, and the night's
    /// <c>logs</c> folder gets <c>recording_&lt;id&gt;.json/.csv/.log</c>. The simulator adds
    /// <c>groundtruth_&lt;id&gt;.jsonl</c> and <c>simulation_&lt;id&gt;.json</c> beside them.
    /// </summary>
    Recording,
}

public sealed record HeadlessRunOptions
{
    /// <summary>The frames folder (<see cref="OutputLayout.Flat"/>) or the recordings root (<see cref="OutputLayout.Recording"/>).</summary>
    public required string OutputFolder { get; init; }

    public OutputLayout Layout { get; init; } = OutputLayout.Flat;

    public FrameFormat Format { get; init; } = FrameFormat.Jpeg;

    /// <summary>Override the scenario's start (e.g. to render one hour of a long night).</summary>
    public DateTimeOffset? StartUtc { get; init; }

    /// <summary>Override the scenario's end.</summary>
    public DateTimeOffset? EndUtc { get; init; }

    public long? MaxFrames { get; init; }

    /// <summary>Write only every Nth frame (ground truth and timing are unaffected).</summary>
    public int Every { get; init; } = 1;

    /// <summary>Camera settings applied on top of the scenario's (e.g. a smaller resolution).</summary>
    public CameraSettings? Camera { get; init; }

    /// <summary><see cref="OutputLayout.Recording"/> only: stop, as the recorder would, when the disk has less free than this.</summary>
    public double MinFreeGb { get; init; } = 5;
}

/// <summary>What a headless run produced (also written to <c>run.json</c>, or <c>simulation_&lt;id&gt;.json</c>).</summary>
public sealed record HeadlessRunSummary(
    string Scenario,
    ulong Seed,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    long FramesRendered,
    long FramesWritten,
    int GroundTruthRecords,
    CameraSettings Camera,
    double ElapsedSeconds,
    string OutputFolder)
{
    public const string FileName = "run.json";

    public OutputLayout Layout { get; init; }

    /// <summary><see cref="OutputLayout.Recording"/>: the recorder session id (the first frame's UTC time, <c>yyyyMMdd_HHmmss</c>).</summary>
    public string? SessionId { get; init; }

    /// <summary>The folder the frames are in.</summary>
    public string? FramesFolder { get; init; }

    /// <summary>The recorder's session sidecar (<see cref="OutputLayout.Recording"/>).</summary>
    public string? SidecarPath { get; init; }

    public string? GroundTruthPath { get; init; }
}

/// <summary>
/// Runs a scenario headless, as fast as possible, writing frames (named with their UTC timestamps, so
/// <see cref="Core.Sources.ReplaySource"/> plays them back with the right times) and the ground truth, either to
/// one folder or in the recorder's own layout (<see cref="OutputLayout"/>).
/// </summary>
public static class HeadlessRunner
{
    /// <summary>Ground truth file name for a recorder session, in the night's <c>logs</c> folder.</summary>
    public static string GroundTruthFileName(string sessionId) => $"groundtruth_{sessionId}.jsonl";

    /// <summary>The simulation's own record (run summary and the scenario) for a recorder session.</summary>
    public static string SimulationFileName(string sessionId) => $"simulation_{sessionId}.json";

    public static async Task<HeadlessRunSummary> RunAsync(
        Scenario scenario,
        HeadlessRunOptions options,
        TimeProvider time,
        IProgress<HeadlessRunSummary>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Every, 1);
        if (options.Layout == OutputLayout.Recording && options.Format != FrameFormat.Jpeg)
        {
            throw new ArgumentException("The recording layout saves JPEGs, as the recorder does; use the flat layout for PNG.");
        }

        var (start, end) = scenario.ResolveTimes();
        scenario = scenario with { StartUtc = options.StartUtc ?? start, EndUtc = options.EndUtc ?? end };
        (start, end) = scenario.ResolveTimes();

        Directory.CreateDirectory(options.OutputFolder);
        var engine = scenario.CreateEngine();
        if (options.Camera is { } camera && engine.Capture is EmulatedCamera emulated)
        {
            emulated.Apply(camera);
        }

        var started = time.GetTimestamp();
        long rendered = 0;
        long written = 0;
        CameraSettings lastSettings = engine.Capture.Settings;
        DateTimeOffset? lastFrameUtc = null;
        var frameInterval = engine.Capture.FrameInterval;

        // The recorder takes its "now" (session start and stop, sidecar updates, log lines) from this clock, which
        // follows the simulated frames rather than the wall clock.
        var clock = new FrameClock(time, start);
        ContinuousRecorder? recorder = null;
        string groundTruthPath;
        if (options.Layout == OutputLayout.Recording)
        {
            var exposureOffset = engine.Capture is EmulatedCamera { Profile.Exposure: { Units: ExposureUnits.Log2Seconds } exposure }
                ? exposure.Log2Offset
                : ExposureConversion.WebcamLog2Offset;
            recorder = new ContinuousRecorder(
                new RecorderOptions
                {
                    Root = options.OutputFolder,
                    MinFreeGb = options.MinFreeGb,
                    TargetFps = 0,
                    QueueCapacity = 32,
                    ExposureSeconds = ExposureConversion.Log2(exposureOffset),
                    Source = new SourceInfo($"Simulated sky: {scenario.Name}", "simulator", $"seed {scenario.Seed}"),
                    Software = SoftwareInfo.FromAssembly(typeof(HeadlessRunner).Assembly),
                },
                clock);
            groundTruthPath = Path.Combine(recorder.Layout.EnsureFolder(ProductKind.Logs, start), $"groundtruth_pending_{Guid.NewGuid():N}.jsonl");
        }
        else
        {
            groundTruthPath = Path.Combine(options.OutputFolder, GroundTruthLog.DefaultFileName);
        }

        try
        {
            await using (var source = new InProcessSimSource(
                new InProcessSimOptions
                {
                    Speed = 0,
                    EndTimeUtc = end,
                    MaxFrames = options.MaxFrames,
                    ChannelCapacity = 4,
                    FullPolicy = FullChannelPolicy.Wait,
                    GroundTruthPath = groundTruthPath,
                },
                time,
                engine,
                ownsEngine: true))
            {
                await source.StartAsync(ct).ConfigureAwait(false);
                await foreach (var frame in source.Frames.ReadAllAsync(ct).ConfigureAwait(false))
                {
                    using (frame)
                    {
                        if (rendered % options.Every == 0)
                        {
                            if (recorder is null)
                            {
                                await WriteFrameAsync(frame, options, ct).ConfigureAwait(false);
                                written++;
                            }
                            else if (await OfferAsync(recorder, clock, frame, ct).ConfigureAwait(false))
                            {
                                written++;
                            }
                        }

                        rendered++;
                        lastSettings = frame.Settings;
                        lastFrameUtc = frame.TimestampUtc;
                        if (progress is not null && rendered % 100 == 0)
                        {
                            progress.Report(Summary(scenario, start, end, rendered, written, 0, lastSettings, time.GetElapsedTime(started), options));
                        }
                    }
                }

                await source.Completion.ConfigureAwait(false);
            }
        }
        finally
        {
            if (recorder is not null)
            {
                // The session stops when the last frame's exposure ends.
                clock.Set((lastFrameUtc ?? start) + frameInterval);
                await recorder.StopAsync().ConfigureAwait(false);
            }
        }

        var records = File.Exists(groundTruthPath) ? GroundTruthLog.ReadFile(groundTruthPath).Count : 0;
        var summary = Summary(scenario, start, end, rendered, written, records, lastSettings, time.GetElapsedTime(started), options);
        if (recorder is null)
        {
            summary = summary with { FramesFolder = summary.OutputFolder, GroundTruthPath = Path.GetFullPath(groundTruthPath) };
            await File.WriteAllTextAsync(
                Path.Combine(options.OutputFolder, HeadlessRunSummary.FileName),
                JsonSerializer.Serialize(summary, Scenario.JsonOptions) + "\n",
                ct).ConfigureAwait(false);
            return summary;
        }

        return await FinishRecordingAsync(recorder, scenario, summary, groundTruthPath, start, ct).ConfigureAwait(false);
    }

    /// <summary>File name for a frame: <c>frame_yyyyMMdd_HHmmss_fff</c>, which replay parses as UTC.</summary>
    public static string FrameFileName(DateTimeOffset utc, FrameFormat format) =>
        "frame_" + utc.UtcDateTime.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture) + (format == FrameFormat.Png ? ".png" : ".jpg");

    /// <summary>Hands one frame to the recorder, waiting (rather than dropping, as a live camera would) while its queue is busy.</summary>
    private static async Task<bool> OfferAsync(ContinuousRecorder recorder, FrameClock clock, Frame frame, CancellationToken ct)
    {
        clock.Set(frame.TimestampUtc);
        while (true)
        {
            while (recorder.Stats.QueueDepth >= recorder.Options.QueueCapacity - 1)
            {
                await Task.Delay(2, ct).ConfigureAwait(false);
            }

            switch (recorder.Offer(frame))
            {
                case OfferResult.Queued:
                    return true;
                case OfferResult.DroppedQueueFull:
                    await Task.Delay(5, ct).ConfigureAwait(false);
                    continue;
                default:
                    // Not recording: the disk guard stopped it, or too many write errors.
                    var stats = recorder.Stats;
                    if (stats.State is RecorderState.DiskFull or RecorderState.Faulted)
                    {
                        throw new IOException($"The recorder stopped ({stats.State}): {stats.LastMessage}");
                    }

                    return false;
            }
        }
    }

    private static async Task<HeadlessRunSummary> FinishRecordingAsync(
        ContinuousRecorder recorder,
        Scenario scenario,
        HeadlessRunSummary summary,
        string pendingGroundTruth,
        DateTimeOffset start,
        CancellationToken ct)
    {
        var logs = Path.GetDirectoryName(pendingGroundTruth)!;

        // Without a session (no frames were recorded) the files are named after the start time.
        var id = recorder.Stats.SessionId ?? start.UtcDateTime.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var groundTruth = Path.Combine(logs, GroundTruthFileName(id));
        if (File.Exists(pendingGroundTruth))
        {
            File.Move(pendingGroundTruth, groundTruth, overwrite: true);
        }

        var sidecar = Path.Combine(logs, $"recording_{id}.json");
        summary = summary with
        {
            SessionId = recorder.Stats.SessionId,
            FramesFolder = recorder.Layout.GetFolder(ProductKind.Continuous, start),
            SidecarPath = File.Exists(sidecar) ? sidecar : null,
            GroundTruthPath = groundTruth,
        };
        await File.WriteAllTextAsync(
            Path.Combine(logs, SimulationFileName(id)),
            JsonSerializer.Serialize(new SimulationRecord(summary, scenario), Scenario.JsonOptions) + "\n",
            ct).ConfigureAwait(false);
        return summary;
    }

    private static async Task WriteFrameAsync(Frame frame, HeadlessRunOptions options, CancellationToken ct)
    {
        var path = Path.Combine(options.OutputFolder, FrameFileName(frame.TimestampUtc, options.Format));
        byte[] bytes;
        if (options.Format == FrameFormat.Jpeg && frame.Encoded is { } encoded)
        {
            bytes = encoded.ToArray();
        }
        else
        {
            var extension = options.Format == FrameFormat.Png ? ".png" : ".jpg";
            ImageEncodingParam[] parameters = options.Format == FrameFormat.Png
                ? [new ImageEncodingParam(ImwriteFlags.PngCompression, 3)]
                : [new ImageEncodingParam(ImwriteFlags.JpegQuality, 95)];
            Cv2.ImEncode(extension, frame.Image, out bytes, parameters);
        }

        await File.WriteAllBytesAsync(path, bytes, ct).ConfigureAwait(false);
    }

    private static HeadlessRunSummary Summary(Scenario s, DateTimeOffset start, DateTimeOffset end, long rendered, long written, int records, CameraSettings camera, TimeSpan elapsed, HeadlessRunOptions o) =>
        new(s.Name, s.Seed, start, end, rendered, written, records, camera, Math.Round(elapsed.TotalSeconds, 2), Path.GetFullPath(o.OutputFolder)) { Layout = o.Layout };

    /// <summary>What <c>simulation_&lt;id&gt;.json</c> holds: the run and the scenario that made it (with its seed), to re-run it.</summary>
    public sealed record SimulationRecord(HeadlessRunSummary Run, Scenario Scenario);

    /// <summary>A clock that reads the time of the latest simulated frame; the local time zone is the real one.</summary>
    private sealed class FrameClock(TimeProvider inner, DateTimeOffset start) : TimeProvider
    {
        private long _utcTicks = start.UtcTicks;

        public override TimeZoneInfo LocalTimeZone => inner.LocalTimeZone;

        public void Set(DateTimeOffset utc) => Interlocked.Exchange(ref _utcTicks, utc.UtcTicks);

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);
    }
}
