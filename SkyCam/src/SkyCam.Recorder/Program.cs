using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using SkyCam.Capture.FlashCap;
using SkyCam.Core;
using SkyCam.Core.Recording;
using SkyCam.Core.Storage;
using SkyCam.Recorder;

// Unattended recorder: FlashCap MJPEG passthrough -> ContinuousRecorder, until Ctrl+C, --duration, or the disk guard.
Console.OutputEncoding = System.Text.Encoding.UTF8;
RecorderCliOptions options;
try
{
    options = RecorderCliOptions.Parse(args);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine(RecorderCliOptions.Usage);
    return 2;
}

if (options.Help)
{
    Console.WriteLine(RecorderCliOptions.Usage);
    return 0;
}

if (options.List)
{
    foreach (var d in FlashCapWebcamSource.ListDevices())
    {
        var largest = d.JpegModes.OrderByDescending(m => m.Width * m.Height).ThenByDescending(m => m.FramesPerSecond).FirstOrDefault();
        Console.WriteLine($"{d.Index}: {d.Name}  (largest MJPEG {largest?.Width}x{largest?.Height} @ {largest?.FramesPerSecond} fps)");
        Console.WriteLine($"    {d.DevicePath}");
    }

    return 0;
}

var time = TimeProvider.System;
using var cts = new CancellationTokenSource();
using var finished = new ManualResetEventSlim();
Console.CancelKeyPress += (_, e) =>
{
    if (!cts.IsCancellationRequested)
    {
        e.Cancel = true;
        Say("Ctrl+C: stopping cleanly (press again to abort)...");
        cts.Cancel();
    }
};

// Closing the console window (or a logoff) gives a few seconds: stop and wait for the recorder to finish.
void OnSignal(PosixSignalContext context)
{
    context.Cancel = true;
    cts.Cancel();
    finished.Wait(TimeSpan.FromSeconds(4));
}

using var onClose = PosixSignalRegistration.Create(PosixSignal.SIGHUP, OnSignal);
using var onTerm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal);
if (options.Duration is { } duration)
{
    cts.CancelAfter(duration);
}

IRecordingSchedule schedule = options.Schedule
    ? new SunBelowSchedule(options.Latitude, options.Longitude, options.SunAltitude)
    : AlwaysRecordSchedule.Instance;

var software = SoftwareInfo.FromAssembly(Assembly.GetEntryAssembly() ?? typeof(Program).Assembly);
Say($"SkyCam.Recorder {software.Version}");
Say(string.Create(
    CultureInfo.InvariantCulture,
    $"Root {Path.GetFullPath(options.Root)}; keep {(options.TargetFps > 0 ? $"{options.TargetFps:0.###} fps" : "every frame")}; min free {options.MinFreeGb:0.#} GB; schedule {schedule.Description}."));
if (schedule.NextChange(time.GetUtcNow()) is { } change)
{
    Say($"Schedule: {(schedule.IsActive(time.GetUtcNow()) ? "recording now, until" : "waiting until")} {change.ToLocalTime():yyyy-MM-dd HH:mm} local.");
}

ContinuousRecorder? recorder = null;
FlashCapWebcamSource? source = null;
IReadOnlyList<DriverControl>? snapshot = null;
string? devicePath = null;
long framesIn = 0;
long sourceDropsBefore = 0;
var exitCode = 0;
var process = Process.GetCurrentProcess();

var status = Task.Run(async () =>
{
    var lastFrames = 0L;
    var lastCpu = process.TotalProcessorTime;
    var lastWall = time.GetTimestamp();
    try
    {
        while (!cts.IsCancellationRequested)
        {
            await Task.Delay(options.StatusInterval, time, cts.Token).ConfigureAwait(false);
            process.Refresh();
            var cpu = process.TotalProcessorTime;
            var wall = time.GetElapsedTime(lastWall);
            lastWall = time.GetTimestamp();
            var cpuPercent = (cpu - lastCpu).TotalSeconds / wall.TotalSeconds * 100;
            lastCpu = cpu;
            var frames = Interlocked.Read(ref framesIn);
            var fps = (frames - lastFrames) / wall.TotalSeconds;
            lastFrames = frames;
            if (recorder is { } r)
            {
                var s = r.Stats;
                Say(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{s.State}: {s.FramesWritten} frames, {s.BytesWritten / 1e6:0.0} MB, {s.AverageFrameBytes / 1e3:0} KB/frame (min {s.MinFrameBytes / 1e3:0}, max {s.MaxFrameBytes / 1e3:0}), coverage {(s.Coverage is { } c ? $"{c:P1}" : "?")}, gaps {s.Gaps}, free {(s.FreeBytes is { } f ? $"{f / 1e9:0.0} GB" : "?")}; camera {fps:0.00} fps; dropped: source {(source?.DroppedFrames ?? 0) + sourceDropsBefore}, queue {s.FramesDropped}; CPU {cpuPercent:0.0}% of one core ({cpuPercent / Environment.ProcessorCount:0.0}% total)"));
                if (s.State is RecorderState.DiskFull or RecorderState.Faulted)
                {
                    exitCode = 3;
                    await cts.CancelAsync().ConfigureAwait(false);
                }
            }
        }
    }
    catch (OperationCanceledException)
    {
    }
});

try
{
    var sourceOptions = new FlashCapOptions
    {
        DeviceIndex = options.DeviceIndex,
        DeviceName = options.DeviceName,
        Width = options.Width,
        Height = options.Height,
        FramesPerSecond = options.ModeFps,
        Initial = options.InitialCamera,
    };

    if (options.RestoreSettings)
    {
        // Snapshot before anything is applied, so exit puts back exactly what was found.
        devicePath = FlashCapWebcamSource.Resolve(sourceOptions)?.DevicePath;
        if (!string.IsNullOrEmpty(devicePath))
        {
            snapshot = await Task.Run(new DirectShowCameraControl(devicePath).Snapshot).ConfigureAwait(false);
            Say($"Saved {snapshot.Count} driver settings to restore on exit.");
        }
    }

    var first = true;
    while (!cts.IsCancellationRequested)
    {
        // Initial settings are applied through the driver before streaming starts (and again after a reconnect).
        source = new FlashCapWebcamSource(sourceOptions, time);
        try
        {
            await source.StartAsync(cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cts.IsCancellationRequested)
        {
            Say($"Could not start the camera: {ex.Message}");
            await source.DisposeAsync().ConfigureAwait(false);
            source = null;
            if (first)
            {
                exitCode = 1;
                break;
            }

            await Delay(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            continue;
        }

        devicePath ??= source.DevicePath;
        var applied = await source.ReadBackAsync().ConfigureAwait(false);
        Say($"{(first ? "Started" : "Reconnected")}: {source.Name}; {applied}");

        recorder ??= CreateRecorder(source, applied);
        first = false;

        try
        {
            await foreach (var frame in source.Frames.ReadAllAsync(cts.Token).ConfigureAwait(false))
            {
                using (frame)
                {
                    Interlocked.Increment(ref framesIn);
                    recorder.Offer(frame);
                }
            }

            if (!cts.IsCancellationRequested)
            {
                Say("The camera stopped delivering frames; reconnecting in 5 s.");
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Say($"Camera error: {ex.Message}; reconnecting in 5 s.");
        }

        sourceDropsBefore += source.DroppedFrames;
        await source.DisposeAsync().ConfigureAwait(false);
        source = null;
        if (!cts.IsCancellationRequested)
        {
            await Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
    }
}
finally
{
    if (source is not null)
    {
        sourceDropsBefore += source.DroppedFrames;
        await source.DisposeAsync().ConfigureAwait(false);
    }

    if (recorder is not null)
    {
        await recorder.StopAsync().ConfigureAwait(false);
        var s = recorder.Stats;
        Say(string.Create(
            CultureInfo.InvariantCulture,
            $"Finished ({s.State}): {s.FramesWritten} frames ({s.PassthroughFrames} passthrough, {s.ReencodedFrames} re-encoded), {s.BytesWritten / 1e6:0.0} MB; bytes/frame min {s.MinFrameBytes:N0}, avg {s.AverageFrameBytes:N0}, max {s.MaxFrameBytes:N0}; coverage {(s.Coverage is { } c ? $"{c:P1}" : "?")}, gaps {s.Gaps}; dropped: source {sourceDropsBefore}, queue {s.FramesDropped}; write errors {s.WriteErrors}."));
    }

    if (snapshot is not null && devicePath is not null)
    {
        var problems = await Task.Run(() => new DirectShowCameraControl(devicePath).Restore(snapshot)).ConfigureAwait(false);
        Say(problems.Count == 0 ? $"Restored {snapshot.Count} driver settings." : $"Restore problems: {string.Join("; ", problems)}");
    }

    await cts.CancelAsync().ConfigureAwait(false);
    await status.ConfigureAwait(false);
    finished.Set();
}

return exitCode;

ContinuousRecorder CreateRecorder(FlashCapWebcamSource s, CameraSettings applied)
{
    var r = new ContinuousRecorder(
        new RecorderOptions
        {
            Root = options.Root,
            TargetFps = options.TargetFps,
            MinFreeGb = options.MinFreeGb,
            Schedule = schedule,
            Source = new SourceInfo(s.Name, "webcam", s.DevicePath),
            Software = software,
        },
        time);
    r.Message += (_, e) => Say(e.Message);
    Say($"Recording to {r.Layout.GetFolder(ProductKind.Continuous)} (camera {applied}).");
    return r;
}

async Task Delay(TimeSpan delay)
{
    try
    {
        await Task.Delay(delay, time, cts.Token).ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
    }
}

static void Say(string message) =>
    Console.WriteLine($"{DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}  {message}");
