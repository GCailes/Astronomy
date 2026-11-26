using System.Globalization;
using System.Threading.Channels;
using FlashCap;
using SkyCam.Core;
using SkyCam.Core.Pipeline;

namespace SkyCam.Capture.FlashCap;

public sealed record FlashCapOptions
{
    /// <summary>
    /// Device by name: an exact (case-insensitive) match wins, else the first name containing it. Used when
    /// <see cref="DeviceIndex"/> is null.
    /// </summary>
    public string? DeviceName { get; init; } = "HD USB CAMERA";

    /// <summary>Device by DirectShow index (the same order as OpenCV's DSHOW indexes). Takes precedence over the name.</summary>
    public int? DeviceIndex { get; init; }

    /// <summary>
    /// Device by DirectShow device path or its instance id (see <see cref="Core.Devices.CameraDeviceCatalog.InstanceKey"/>).
    /// Takes precedence over the index and name; if that device isn't connected, starting fails.
    /// </summary>
    public string? DeviceId { get; init; }

    public int Width { get; init; } = 3840;

    public int Height { get; init; } = 2160;

    /// <summary>
    /// The pixel format: <c>MJPG</c> (the default) passes the camera's own JPEGs through; an uncompressed format
    /// such as <c>YUY2</c> is converted to a bitmap by FlashCap (and compressed by the recorder).
    /// </summary>
    public string FourCC { get; init; } = "MJPG";

    /// <summary>
    /// The mode's nominal frame rate to pick (nearest). Null picks the fastest. Long exposures lower the real
    /// rate whatever the mode says (exposure 0 ≈ 2.13 fps on the 4K fisheye).
    /// </summary>
    public double? FramesPerSecond { get; init; }

    /// <summary>Exposure, auto exposure and gain to apply (through the driver) before streaming starts. Null leaves the driver as it is.</summary>
    public CameraSettings? Initial { get; init; }

    /// <summary>Frames buffered for the reader. Frames hold only JPEG bytes (~0.35 MB at 4K), so this can be generous.</summary>
    public int ChannelCapacity { get; init; } = 8;

    public FullChannelPolicy FullPolicy { get; init; } = FullChannelPolicy.DropOldest;

    /// <summary>How long to wait for the first frame.</summary>
    public TimeSpan OpenTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>With no frame for this long, the device is treated as disconnected and the source faults.</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(15);
}

/// <summary>A device FlashCap can open, with every mode it advertises (MJPEG and uncompressed).</summary>
public sealed record FlashCapDeviceInfo(int Index, string Name, string DevicePath, IReadOnlyList<CameraMode> Modes);

/// <summary>
/// A webcam read through FlashCap (DirectShow) in MJPEG mode, delivering the camera's own JPEG bytes unchanged
/// (true passthrough: plan §9.6 item 2).
/// </summary>
/// <remarks>
/// <para>
/// Each <see cref="Frame"/> is made with <see cref="Frame.FromEncoded"/>: it holds a copy of the camera's JPEG and
/// decodes it only if something reads <see cref="Frame.Image"/> (the live view, a detector). Recording therefore
/// costs a memory copy and a file write per frame, with no decoding or re-encoding. Measured on the 4K fisheye:
/// 30 fps at 3840×2160 (OpenCV, which always decodes, managed ~21 fps under DSHOW).
/// </para>
/// <para>
/// Timestamps come from the injected <see cref="TimeProvider"/> when FlashCap hands the frame over (the end of
/// the exposure plus USB transfer). <see cref="DroppedFrames"/> counts frames the bounded channel dropped plus
/// gaps in FlashCap's frame index (frames lost before they reached this source).
/// </para>
/// <para>
/// Camera control goes to the driver through <see cref="DirectShowCameraControl"/>, live while streaming.
/// FlashCap gives no disconnect event, so a watchdog faults the source when no frame arrives for
/// <see cref="FlashCapOptions.StallTimeout"/>.
/// </para>
/// </remarks>
public sealed class FlashCapWebcamSource : IFrameSource, ICameraControl
{
    private readonly FlashCapOptions _options;
    private readonly TimeProvider _time;
    private readonly DropCountingChannel<Frame> _channel;
    private readonly TaskCompletionSource _firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _cts = new();
    private CaptureDevice? _device;
    private DirectShowCameraControl? _control;
    private Task? _watchdog;
    private volatile CameraSettings _applied = CameraSettings.Unknown;
    private CameraSettings _mode = CameraSettings.Unknown;
    private long _sequence;
    private long _lastFrameIndex = -1;
    private long _sourceDropped;
    private long _lastFrameTicks;
    private int _started;
    private int _stopped;

    public FlashCapWebcamSource(FlashCapOptions options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        _options = options;
        _time = time;
        _channel = FrameChannel.Create(options.ChannelCapacity, options.FullPolicy);
        Name = options.DeviceIndex is { } i ? $"FlashCap {i} (MJPEG passthrough)" : $"FlashCap '{options.DeviceName}' (MJPEG passthrough)";
    }

    public event EventHandler<FrameSourceFaultedEventArgs>? Faulted;

    public string Name { get; private set; }

    public CameraCapabilities Capabilities { get; private set; } = CameraCapabilities.None;

    public ChannelReader<Frame> Frames => _channel.Reader;

    public long DroppedFrames => _channel.DroppedCount + Interlocked.Read(ref _sourceDropped);

    /// <summary>The device's DirectShow path, once started.</summary>
    public string? DevicePath { get; private set; }

    /// <summary>The settings frames are stamped with: the mode plus the driver's last read-back.</summary>
    public CameraSettings AppliedSettings => _applied;

    /// <summary>Driver controls, for snapshots and restores. Null until started.</summary>
    public DirectShowCameraControl? Control => _control;

    /// <summary>
    /// DirectShow devices FlashCap sees, in index order, with every mode they advertise (read from the device's
    /// media types without opening a capture).
    /// </summary>
    public static IReadOnlyList<FlashCapDeviceInfo> ListDevices() =>
        [.. DirectShowDescriptors().Select((d, i) => new FlashCapDeviceInfo(
            i,
            d.Name,
            d.Identity?.ToString() ?? string.Empty,
            [.. d.Characteristics
                .Where(c => c.PixelFormat != PixelFormats.Unknown)
                .Select(c => new CameraMode(c.Width, c.Height, FourCCOf(c), Math.Round((double)c.FramesPerSecond, 3)))
                .Distinct()]))];

    /// <summary><c>MJPG</c>, <c>YUY2</c>, <c>NV12</c>, … for a FlashCap media type.</summary>
    internal static string FourCCOf(VideoCharacteristics c) => c.PixelFormat switch
    {
        PixelFormats.JPEG => "MJPG",
        PixelFormats.YUYV => "YUY2",
        PixelFormats.UYVY => "UYVY",
        PixelFormats.NV12 => "NV12",
        _ when !string.IsNullOrWhiteSpace(c.RawPixelFormat) && c.RawPixelFormat.Length <= 8 => c.RawPixelFormat.Trim().ToUpperInvariant(),
        var p => p.ToString(),
    };

    /// <summary>The device <paramref name="options"/> selects, or null if none matches.</summary>
    public static FlashCapDeviceInfo? Resolve(FlashCapOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var devices = DirectShowDescriptors();
        var picked = Pick(devices, options);
        return picked is null ? null : ListDevices()[devices.IndexOf(picked)];
    }

    /// <remarks>
    /// FlashCap's open and start are not interrupted part-way (they get no token), so a cancelled start never
    /// leaves a half-built graph behind: the device is closed as soon as the current step returns.
    /// </remarks>
    public Task StartAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("A frame source can only be started once.");
        }

        // A fault just as the start is abandoned may leave _firstFrame faulted with nobody to await it.
        _ = _firstFrame.Task.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return StartCoreAsync(ct).CancelledUnlessStarted(ct);
    }

    /// <summary>True once the first frame arrived; false if cancelled (the device is then closed).</summary>
    private async Task<bool> StartCoreAsync(CancellationToken ct)
    {
        try
        {
            if (!await Task.Run(() => OpenAsync(ct), CancellationToken.None).ConfigureAwait(false))
            {
                await StopAsync().ConfigureAwait(false);
                return false;
            }

            var first = _firstFrame.Task;
            await first.WaitAsync(_options.OpenTimeout, _time, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (ct.IsCancellationRequested)
            {
                await StopAsync().ConfigureAwait(false);
                return false;
            }

            if (!first.IsCompleted)
            {
                throw new TimeoutException($"{Name}: no frame within {_options.OpenTimeout.TotalSeconds:0} s of opening {_mode}.");
            }

            await first.ConfigureAwait(false); // rethrows a fault before the first frame
        }
        catch
        {
            await StopAsync().ConfigureAwait(false);
            throw;
        }

        _watchdog = Task.Run(() => WatchdogAsync(_cts.Token), CancellationToken.None);
        return true;
    }

    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            if (_watchdog is { } w)
            {
                await w.ConfigureAwait(false);
            }

            return;
        }

        await _cts.CancelAsync().ConfigureAwait(false);
        await CloseDeviceAsync().ConfigureAwait(false);
        if (_watchdog is { } watchdog)
        {
            await watchdog.ConfigureAwait(false);
        }

        _channel.TryComplete();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        FrameChannel.DrainAndDispose(_channel.Reader);
        _cts.Dispose();
    }

    public async Task<CameraSettings> ApplyAsync(CameraSettings requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        var control = _control ?? throw new InvalidOperationException("The camera is not running.");
        var readBack = await Task.Run(() => control.Apply(requested)).ConfigureAwait(false);
        return _applied = Merge(readBack);
    }

    public async Task<CameraSettings> ReadBackAsync()
    {
        var control = _control ?? throw new InvalidOperationException("The camera is not running.");
        var readBack = await Task.Run(control.ReadBack).ConfigureAwait(false);
        return _applied = Merge(readBack);
    }

    /// <summary>Opens and starts the device; false if <paramref name="ct"/> was cancelled (whatever opened is left for <see cref="StopAsync"/>).</summary>
    private async Task<bool> OpenAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return false;
        }

        var descriptors = DirectShowDescriptors();
        var descriptor = Pick(descriptors, _options)
            ?? throw new InvalidOperationException(
                $"No DirectShow camera matches {(_options.DeviceIndex is { } i ? $"index {i}" : $"'{_options.DeviceName}'")}. Devices: "
                + string.Join("; ", descriptors.Select((d, n) => $"{n}: {d.Name}")));

        var fourCC = string.IsNullOrWhiteSpace(_options.FourCC) ? "MJPG" : _options.FourCC.Trim().ToUpperInvariant();
        var passthrough = Core.Devices.CameraModeList.IsMjpeg(fourCC);
        if (passthrough)
        {
            fourCC = "MJPG";
        }

        var format = descriptor.Characteristics
            .Where(c => c.PixelFormat != PixelFormats.Unknown && FourCCOf(c) == fourCC)
            .ToList();
        var matching = format.Where(c => c.Width == _options.Width && c.Height == _options.Height).ToList();
        if (matching.Count == 0)
        {
            var sizes = format.Select(c => $"{c.Width}x{c.Height}").Distinct();
            throw new NotSupportedException(
                $"{descriptor.Name} offers no {fourCC} mode at {_options.Width}x{_options.Height} through FlashCap. {fourCC} sizes: {string.Join(", ", sizes)}.");
        }

        var characteristics = _options.FramesPerSecond is { } want
            ? matching.OrderBy(c => Math.Abs((double)c.FramesPerSecond - want)).First()
            : matching.OrderByDescending(c => (double)c.FramesPerSecond).First();

        DevicePath = descriptor.Identity?.ToString();
        Name = passthrough ? $"{descriptor.Name} (FlashCap MJPEG passthrough)" : $"{descriptor.Name} (FlashCap {fourCC})";
        _mode = new CameraSettings
        {
            Width = characteristics.Width,
            Height = characteristics.Height,
            FourCC = fourCC,
            FramesPerSecond = Math.Round((double)characteristics.FramesPerSecond, 3),
            Backend = "FlashCap DirectShow",
        };

        ValueRange? exposureRange = null;
        ValueRange? gainRange = null;
        if (!string.IsNullOrEmpty(DevicePath))
        {
            _control = new DirectShowCameraControl(DevicePath);
            if (_options.Initial is { } initial)
            {
                _control.Apply(initial);
            }

            (exposureRange, gainRange) = _control.ReadRanges();
            _applied = Merge(_control.ReadBack());
        }
        else
        {
            _applied = _mode;
        }

        Capabilities = new CameraCapabilities(
            [.. format.Select(c => new CameraMode(c.Width, c.Height, fourCC, Math.Round((double)c.FramesPerSecond, 3))).Distinct()],
            exposureRange,
            gainRange,
            SupportsControl: _control is not null);

        if (ct.IsCancellationRequested)
        {
            return false;
        }

        // No token: cancelling inside FlashCap's open could leave the DirectShow graph half-built. The device is
        // kept in _device either way, so StopAsync closes it. Uncompressed formats are converted to a BMP image
        // (which Frame decodes and the recorder compresses); MJPEG stays the camera's own bytes.
        _device = await descriptor.OpenAsync(
            characteristics,
            passthrough ? TranscodeFormats.DoNotTranscode : TranscodeFormats.Auto,
            isScattering: false,
            maxQueuingFrames: 4,
            OnPixelBuffer,
            CancellationToken.None).ConfigureAwait(false);
        if (ct.IsCancellationRequested)
        {
            return false;
        }

        Volatile.Write(ref _lastFrameTicks, _time.GetTimestamp());
        await _device.StartAsync(CancellationToken.None).ConfigureAwait(false);
        return !ct.IsCancellationRequested;
    }

    private void OnPixelBuffer(PixelBufferScope scope)
    {
        try
        {
            if (Volatile.Read(ref _stopped) != 0)
            {
                return;
            }

            var bytes = scope.Buffer.CopyImage();
            var index = scope.Buffer.FrameIndex;
            scope.ReleaseNow();

            if (_lastFrameIndex >= 0 && index > _lastFrameIndex + 1)
            {
                Interlocked.Add(ref _sourceDropped, index - _lastFrameIndex - 1);
            }

            _lastFrameIndex = index;
            Volatile.Write(ref _lastFrameTicks, _time.GetTimestamp());
            if (bytes.Length < 4)
            {
                return;
            }

            var frame = Frame.FromEncoded(bytes, _time.GetUtcNow(), _sequence++, _applied);
            if (!_channel.TryWrite(frame))
            {
                frame.Dispose();
            }

            _firstFrame.TrySetResult();
        }
        catch (Exception ex)
        {
            _ = FaultAsync(ex);
        }
    }

    private async Task WatchdogAsync(CancellationToken ct)
    {
        var period = TimeSpan.FromSeconds(Math.Clamp(_options.StallTimeout.TotalSeconds / 4, 0.25, 2));
        while (true)
        {
            // Stopping cancels the wait; end quietly rather than throwing on every stop.
            await Task.Delay(period, _time, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            var silent = _time.GetElapsedTime(Volatile.Read(ref _lastFrameTicks));
            if (silent > _options.StallTimeout)
            {
                await FaultAsync(new IOException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{Name}: no frame for {silent.TotalSeconds:0} s; the camera may have been disconnected."))).ConfigureAwait(false);
                return;
            }
        }
    }

    private async Task FaultAsync(Exception ex)
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            return;
        }

        await _cts.CancelAsync().ConfigureAwait(false);
        await CloseDeviceAsync().ConfigureAwait(false);
        _firstFrame.TrySetException(ex);
        Faulted?.Invoke(this, new FrameSourceFaultedEventArgs(ex));
        _channel.TryComplete(ex);
    }

    private async Task CloseDeviceAsync()
    {
        var device = Interlocked.Exchange(ref _device, null);
        if (device is null)
        {
            return;
        }

        try
        {
            await device.StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Stopping a device that has gone away can throw; disposing still releases it.
        }
        finally
        {
            await device.DisposeAsync().ConfigureAwait(false);
        }
    }

    private CameraSettings Merge(CameraSettings readBack) => _mode with
    {
        AutoExposure = readBack.AutoExposure,
        Exposure = readBack.Exposure,
        Gain = readBack.Gain,
    };

    private static List<CaptureDeviceDescriptor> DirectShowDescriptors() =>
        [.. new CaptureDevices().EnumerateDescriptors().Where(d => d.DeviceType == DeviceTypes.DirectShow)];

    internal static CaptureDeviceDescriptor? Pick(IReadOnlyList<CaptureDeviceDescriptor> devices, FlashCapOptions options)
    {
        if (Core.Devices.CameraDeviceCatalog.InstanceKey(options.DeviceId) is { } key)
        {
            // Strict: a missing camera is an error, not a reason to open whichever device has its old index.
            return devices.FirstOrDefault(d => Core.Devices.CameraDeviceCatalog.InstanceKey(d.Identity?.ToString()) == key);
        }

        if (options.DeviceIndex is { } index)
        {
            return index >= 0 && index < devices.Count ? devices[index] : null;
        }

        if (string.IsNullOrWhiteSpace(options.DeviceName))
        {
            return devices.FirstOrDefault();
        }

        return devices.FirstOrDefault(d => string.Equals(d.Name, options.DeviceName, StringComparison.OrdinalIgnoreCase))
            ?? devices.FirstOrDefault(d => d.Name.Contains(options.DeviceName, StringComparison.OrdinalIgnoreCase));
    }
}
