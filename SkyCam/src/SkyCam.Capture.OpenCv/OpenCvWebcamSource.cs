using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using OpenCvSharp;
using SkyCam.Core;
using SkyCam.Core.Pipeline;

namespace SkyCam.Capture.OpenCv;

public sealed record WebcamOptions
{
    public int DeviceIndex { get; init; }

    public CaptureBackend Backend { get; init; } = CaptureBackend.DShow;

    /// <summary>The device's name, for <see cref="OpenCvWebcamSource.Name"/> only (OpenCV opens by index).</summary>
    public string? DeviceName { get; init; }

    /// <summary>Settings to request when the device is opened. Null properties are left at the driver's defaults.</summary>
    public CameraSettings Requested { get; init; } = new() { FourCC = "MJPG" };

    public int ChannelCapacity { get; init; } = 4;

    public FullChannelPolicy FullPolicy { get; init; } = FullChannelPolicy.DropOldest;

    /// <summary>Consecutive failed reads after which the device is treated as disconnected.</summary>
    public int MaxConsecutiveFailures { get; init; } = 20;

    /// <summary>How long to wait for the first frame. MSMF takes ~25 s to open the 4K fisheye and up to ~50 s more for the first switch to 4K.</summary>
    public TimeSpan OpenTimeout { get; init; } = TimeSpan.FromSeconds(120);
}

/// <summary>
/// A webcam read through OpenCV's <see cref="VideoCapture"/> (DirectShow or Media Foundation).
/// </summary>
/// <remarks>
/// <para>
/// The device is opened, read and controlled on one dedicated thread, because <see cref="VideoCapture"/> is not
/// thread-safe and Media Foundation prefers a single thread. <see cref="ApplyAsync"/> and
/// <see cref="ReadBackAsync"/> queue work to that thread, which runs it between frames.
/// </para>
/// <para>
/// Frames go into a bounded channel that drops (and disposes) the oldest frame when the reader falls behind, so
/// capture never stalls. When reads keep failing (e.g. the USB cable is pulled) the source raises
/// <see cref="Faulted"/> and completes <see cref="Frames"/> with the error.
/// </para>
/// </remarks>
public sealed class OpenCvWebcamSource : IFrameSource, ICameraControl
{
    private readonly WebcamOptions _options;
    private readonly TimeProvider _time;
    private readonly DropCountingChannel<Frame> _channel;
    private readonly ConcurrentQueue<ControlRequest> _controlQueue = new();
    private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _stopRequested;
    private volatile CameraSettings _applied = CameraSettings.Unknown;
    private Thread? _thread;
    private int _started;

    public OpenCvWebcamSource(WebcamOptions options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        _options = options;
        _time = time;
        _channel = FrameChannel.Create(options.ChannelCapacity, options.FullPolicy);
        Name = string.IsNullOrWhiteSpace(options.DeviceName)
            ? $"Webcam {options.DeviceIndex} ({BackendName(options.Backend)})"
            : $"{options.DeviceName} (index {options.DeviceIndex}, {BackendName(options.Backend)})";
    }

    public event EventHandler<FrameSourceFaultedEventArgs>? Faulted;

    public string Name { get; }

    public CameraCapabilities Capabilities { get; private set; } = CameraCapabilities.None;

    public ChannelReader<Frame> Frames => _channel.Reader;

    public long DroppedFrames => _channel.DroppedCount;

    /// <summary>The settings the device reported after the last open or apply.</summary>
    public CameraSettings AppliedSettings => _applied;

    /// <remarks>
    /// Opening a <see cref="VideoCapture"/> is a blocking native call that cannot be interrupted (DSHOW takes ~6 s
    /// on the 4K fisheye, MSMF over a minute). Cancelling returns at once; the capture thread releases the device as
    /// soon as the open returns, and <see cref="StopAsync"/> / disposing wait for that.
    /// </remarks>
    public Task StartAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("A frame source can only be started once.");
        }

        _thread = new Thread(CaptureLoop)
        {
            IsBackground = true,
            Name = $"SkyCam capture {_options.DeviceIndex}",
        };
        _thread.Start();

        // An open that fails just as the start is abandoned may fault _opened with nobody left to await it.
        _ = _opened.Task.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return WaitForOpenAsync(ct).CancelledUnlessStarted(ct);
    }

    /// <summary>True once open; false if cancelled (the capture thread is then told to release the device).</summary>
    private async Task<bool> WaitForOpenAsync(CancellationToken ct)
    {
        var opened = _opened.Task;
        await opened.WaitAsync(_options.OpenTimeout, _time, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (ct.IsCancellationRequested)
        {
            _stopRequested = true;
            return false;
        }

        if (opened.IsCompleted)
        {
            await opened.ConfigureAwait(false); // rethrows the open's error
            return true;
        }

        _stopRequested = true;
        throw new TimeoutException($"{Name}: not open within {_options.OpenTimeout.TotalSeconds:0} s.");
    }

    public async Task StopAsync()
    {
        _stopRequested = true;
        if (_thread is null)
        {
            _channel.TryComplete();
            return;
        }

        await _stopped.Task.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        FrameChannel.DrainAndDispose(_channel.Reader);
    }

    public Task<CameraSettings> ApplyAsync(CameraSettings requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        return RunOnCaptureThread(capture =>
        {
            Apply(capture, requested, _options.Backend);
            return _applied = ReadBack(capture, _options.Backend);
        });
    }

    public Task<CameraSettings> ReadBackAsync() =>
        RunOnCaptureThread(capture => _applied = ReadBack(capture, _options.Backend));

    private Task<CameraSettings> RunOnCaptureThread(Func<VideoCapture, CameraSettings> work)
    {
        if (!_opened.Task.IsCompletedSuccessfully || _stopped.Task.IsCompleted)
        {
            throw new InvalidOperationException("The camera is not running.");
        }

        var tcs = new TaskCompletionSource<CameraSettings>(TaskCreationOptions.RunContinuationsAsynchronously);
        _controlQueue.Enqueue(new ControlRequest(work, tcs));
        return tcs.Task;
    }

    private void CaptureLoop()
    {
        VideoCapture? capture = null;
        Exception? fault = null;
        try
        {
            try
            {
                capture = new VideoCapture(_options.DeviceIndex, ToApi(_options.Backend));
                if (!capture.IsOpened())
                {
                    throw new InvalidOperationException(
                        $"Cannot open camera {_options.DeviceIndex} with backend {BackendName(_options.Backend)}.");
                }

                if (_stopRequested)
                {
                    return; // stopped while the open was blocking: release the device at once (finally)
                }

                Apply(capture, _options.Requested, _options.Backend);
                _applied = ReadBack(capture, _options.Backend);
                Capabilities = new CameraCapabilities(
                    [new CameraMode(_applied.Width ?? 0, _applied.Height ?? 0, _applied.FourCC, _applied.FramesPerSecond)],
                    SupportsControl: true);
            }
            catch (Exception ex)
            {
                if (_stopRequested)
                {
                    // Nobody is waiting for this open any more (the start was cancelled or timed out).
                    Trace.TraceWarning($"{Name}: open failed after the start was abandoned: {ex.Message}");
                    _opened.TrySetCanceled();
                    return;
                }

                _opened.TrySetException(ex);
                fault = ex;
                return;
            }

            _opened.TrySetResult();

            long sequence = 0;
            var failures = 0;
            while (!_stopRequested)
            {
                while (_controlQueue.TryDequeue(out var request))
                {
                    try
                    {
                        request.Completion.TrySetResult(request.Work(capture));
                    }
                    catch (Exception ex)
                    {
                        request.Completion.TrySetException(ex);
                    }
                }

                var image = new Mat();
                bool ok;
                try
                {
                    ok = capture.Read(image) && !image.Empty();
                }
                catch
                {
                    image.Dispose();
                    throw;
                }

                if (!ok)
                {
                    image.Dispose();
                    if (++failures >= _options.MaxConsecutiveFailures || !capture.IsOpened())
                    {
                        throw new IOException(
                            $"Camera {_options.DeviceIndex} stopped delivering frames ({failures} failed reads); it may have been disconnected.");
                    }

                    Thread.Sleep(50);
                    continue;
                }

                failures = 0;
                var frame = new Frame(image, _time.GetUtcNow(), sequence++, _applied);
                if (!_channel.TryWrite(frame))
                {
                    frame.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            fault = ex;
            Faulted?.Invoke(this, new FrameSourceFaultedEventArgs(ex));
        }
        finally
        {
            capture?.Release();
            capture?.Dispose();
            while (_controlQueue.TryDequeue(out var late))
            {
                late.Completion.TrySetException(new InvalidOperationException("The camera stopped."));
            }

            _channel.TryComplete(fault);
            _stopped.TrySetResult();
        }
    }

    /// <summary>Sets the non-null properties.</summary>
    /// <remarks>
    /// Measured on the 4K fisheye (Phase 3): under DSHOW the FOURCC must come <em>after</em> the size, or the driver
    /// falls back to YUY2 (1 fps at 4K instead of ~22 fps MJPG). Under MSMF, setting any FOURCC makes every read fail
    /// ("_step &gt;= minstep"), so it is skipped there and MSMF picks the format itself (MJPG at 4K).
    /// </remarks>
    internal static void Apply(VideoCapture capture, CameraSettings s, CaptureBackend backend)
    {
        if (s.Width is { } w)
        {
            capture.Set(VideoCaptureProperties.FrameWidth, w);
        }

        if (s.Height is { } h)
        {
            capture.Set(VideoCaptureProperties.FrameHeight, h);
        }

        if (s.FourCC is { Length: 4 } fourcc && backend != CaptureBackend.Msmf)
        {
            capture.Set(VideoCaptureProperties.FourCC, VideoWriter.FourCC(fourcc[0], fourcc[1], fourcc[2], fourcc[3]));
        }

        if (s.FramesPerSecond is { } fps)
        {
            capture.Set(VideoCaptureProperties.Fps, fps);
        }

        if (s.AutoExposure is { } auto)
        {
            // Measured in Phase 3: 0.75 turns auto on under both backends; 0 turns it off under both. The usual
            // OpenCV "0.25 = manual" works under DSHOW but MSMF treats any non-zero value as auto.
            capture.Set(VideoCaptureProperties.AutoExposure, auto ? 0.75 : 0);
        }

        if (s.Exposure is { } exposure)
        {
            capture.Set(VideoCaptureProperties.Exposure, exposure);
        }

        if (s.Gain is { } gain)
        {
            capture.Set(VideoCaptureProperties.Gain, gain);
        }
    }

    internal static CameraSettings ReadBack(VideoCapture capture, CaptureBackend backend)
    {
        var fourcc = DecodeFourCC((int)capture.Get(VideoCaptureProperties.FourCC));
        string backendName;
        try
        {
            backendName = capture.GetBackendName();
        }
        catch (OpenCVException)
        {
            backendName = BackendName(backend);
        }

        // Drivers report unsupported properties as 0 or -1; exposure is legitimately negative, so only fps is filtered.
        var fps = capture.Get(VideoCaptureProperties.Fps);
        return new CameraSettings
        {
            Width = (int)capture.Get(VideoCaptureProperties.FrameWidth),
            Height = (int)capture.Get(VideoCaptureProperties.FrameHeight),
            FramesPerSecond = fps > 0 ? fps : null,
            FourCC = fourcc,
            // Neither backend reports the auto flag (DSHOW returns -1, MSMF always 0), so it is left unknown.
            AutoExposure = null,
            Exposure = capture.Get(VideoCaptureProperties.Exposure),
            Gain = capture.Get(VideoCaptureProperties.Gain),
            Backend = backendName,
        };
    }

    public static string? DecodeFourCC(int code)
    {
        if (code <= 0)
        {
            return null;
        }

        Span<char> chars = stackalloc char[4];
        for (var i = 0; i < 4; i++)
        {
            var c = (char)((code >> (8 * i)) & 0xFF);
            chars[i] = char.IsAsciiLetterOrDigit(c) || c == ' ' ? c : '?';
        }

        return new string(chars);
    }

    private sealed record ControlRequest(
        Func<VideoCapture, CameraSettings> Work,
        TaskCompletionSource<CameraSettings> Completion);

    private static VideoCaptureAPIs ToApi(CaptureBackend backend) => backend switch
    {
        CaptureBackend.DShow => VideoCaptureAPIs.DSHOW,
        CaptureBackend.Msmf => VideoCaptureAPIs.MSMF,
        _ => VideoCaptureAPIs.ANY,
    };

    private static string BackendName(CaptureBackend backend) => backend switch
    {
        CaptureBackend.DShow => "DSHOW",
        CaptureBackend.Msmf => "MSMF",
        _ => "ANY",
    };
}
