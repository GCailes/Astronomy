using System.Globalization;
using System.Text.Json;
using OpenCvSharp;
using SkyCam.Core;
using SkyCam.Core.Pipeline;
using SkyCam.Simulation.Camera;
using SkyCam.Simulation.GroundTruth;

namespace SkyCam.Simulation.Scenarios;

/// <summary>Image format for frames written by the <see cref="HeadlessRunner"/>.</summary>
public enum FrameFormat
{
    /// <summary>JPEG; MJPEG camera frames are written byte-for-byte (passthrough), others at quality 95.</summary>
    Jpeg,

    /// <summary>Lossless PNG of the decoded frame.</summary>
    Png,
}

public sealed record HeadlessRunOptions
{
    public required string OutputFolder { get; init; }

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
}

/// <summary>What a headless run produced (also written to <c>run.json</c>).</summary>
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
}

/// <summary>
/// Runs a scenario headless, as fast as possible, writing frames (named with their UTC timestamps, so
/// <see cref="Core.Sources.ReplaySource"/> plays them back with the right times) and the ground truth to a folder.
/// </summary>
public static class HeadlessRunner
{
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
        var groundTruthPath = Path.Combine(options.OutputFolder, GroundTruthLog.DefaultFileName);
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
                        await WriteFrameAsync(frame, options, ct).ConfigureAwait(false);
                        written++;
                    }

                    rendered++;
                    lastSettings = frame.Settings;
                    if (progress is not null && rendered % 100 == 0)
                    {
                        progress.Report(Summary(scenario, start, end, rendered, written, 0, lastSettings, time.GetElapsedTime(started), options));
                    }
                }
            }

            await source.Completion.ConfigureAwait(false);
        }

        var records = File.Exists(groundTruthPath) ? GroundTruthLog.ReadFile(groundTruthPath).Count : 0;
        var summary = Summary(scenario, start, end, rendered, written, records, lastSettings, time.GetElapsedTime(started), options);
        await File.WriteAllTextAsync(
            Path.Combine(options.OutputFolder, HeadlessRunSummary.FileName),
            JsonSerializer.Serialize(summary, Scenario.JsonOptions) + "\n",
            ct).ConfigureAwait(false);
        return summary;
    }

    /// <summary>File name for a frame: <c>frame_yyyyMMdd_HHmmss_fff</c>, which replay parses as UTC.</summary>
    public static string FrameFileName(DateTimeOffset utc, FrameFormat format) =>
        "frame_" + utc.UtcDateTime.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture) + (format == FrameFormat.Png ? ".png" : ".jpg");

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
        new(s.Name, s.Seed, start, end, rendered, written, records, camera, Math.Round(elapsed.TotalSeconds, 2), Path.GetFullPath(o.OutputFolder));
}
