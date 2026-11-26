using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using OpenCvSharp;
using SkyCam.Core.Storage;

namespace SkyCam.Core.Recording;

public sealed record RecorderOptions
{
    /// <summary>Recordings root; frames go to <c>Root\YYYY\YYYY-MM-DD\continuous</c> (plan §9.6 item 7).</summary>
    public required string Root { get; init; }

    /// <summary>
    /// Frames per second to keep. Zero or less (the default) keeps every frame the camera delivers. Decimating leaves
    /// gaps: at exposure 0 the camera gives ~2.13 fps of ~0.46 s exposures, covering almost all the time, and 1 fps
    /// would throw away every other frame (and about half of the sky time).
    /// </summary>
    public double TargetFps { get; init; }

    /// <summary>Recording stops (cleanly, with a log entry) when the volume has less than this free.</summary>
    public double MinFreeGb { get; init; } = 20;

    /// <summary>Frames waiting to be written. When full, new frames are dropped (and counted) rather than blocking capture.</summary>
    public int QueueCapacity { get; init; } = 64;

    /// <summary>Local hour before which an instant belongs to the previous night's folder (see <see cref="RecordingLayout"/>).</summary>
    public int NightRolloverHour { get; init; } = 12;

    /// <summary>When to record; null records all the time.</summary>
    public IRecordingSchedule? Schedule { get; init; }

    /// <summary>
    /// Converts a frame's settings to its exposure time in seconds, for coverage and gap detection; null when
    /// unknown (e.g. auto exposure). The default is the 4K fisheye's measured law (Phase 3).
    /// </summary>
    public Func<CameraSettings, double?> ExposureSeconds { get; init; } = ExposureConversion.Log2(ExposureConversion.WebcamLog2Offset);

    /// <summary>An interval longer than this many times the expected one (exposure, mode rate or decimation) counts as a gap.</summary>
    public double GapFactor { get; init; } = 1.5;

    /// <summary>JPEG quality used only for frames that carry no JPEG bytes of their own (non-passthrough sources).</summary>
    public int ReencodeQuality { get; init; } = 95;

    /// <summary>How often the session sidecar is rewritten while recording, so a crash still leaves a current one.</summary>
    public TimeSpan SidecarInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Where the frames come from, for the sidecar.</summary>
    public SourceInfo Source { get; init; } = new("unknown", "unknown");

    public SoftwareInfo Software { get; init; } = SoftwareInfo.FromAssembly(typeof(ContinuousRecorder).Assembly);
}

public enum RecorderState
{
    /// <summary>Running, but no frame has been kept yet.</summary>
    Idle,

    /// <summary>Running; the schedule says not to record now.</summary>
    Waiting,

    Recording,

    /// <summary>Stopped by <see cref="ContinuousRecorder.StopAsync"/>.</summary>
    Stopped,

    /// <summary>Stopped because free space fell below <see cref="RecorderOptions.MinFreeGb"/>.</summary>
    DiskFull,

    /// <summary>Stopped after repeated write errors.</summary>
    Faulted,
}

/// <summary>What <see cref="ContinuousRecorder.Offer"/> did with a frame.</summary>
public enum OfferResult
{
    Queued,
    SkippedByDecimation,
    OutsideSchedule,

    /// <summary>The write queue was full; the frame was dropped and counted.</summary>
    DroppedQueueFull,

    /// <summary>The recorder has stopped (or disk is full); nothing more is recorded.</summary>
    NotRecording,

    /// <summary>The frame could not be turned into JPEG bytes.</summary>
    Unencodable,
}

/// <summary>A snapshot of the recorder's counters.</summary>
public sealed record RecorderStats
{
    public RecorderState State { get; init; }

    public string? SessionId { get; init; }

    public long FramesWritten { get; init; }

    public long BytesWritten { get; init; }

    public long MinFrameBytes { get; init; }

    public long MaxFrameBytes { get; init; }

    public double AverageFrameBytes => FramesWritten > 0 ? (double)BytesWritten / FramesWritten : 0;

    public long FramesDropped { get; init; }

    public long FramesSkippedByDecimation { get; init; }

    public long FramesOutsideSchedule { get; init; }

    public long PassthroughFrames { get; init; }

    public long ReencodedFrames { get; init; }

    public long WriteErrors { get; init; }

    /// <summary>Free space at the last check, if known.</summary>
    public long? FreeBytes { get; init; }

    public string? LastFile { get; init; }

    public string? LastMessage { get; init; }

    public int QueueDepth { get; init; }

    /// <summary>Current session's exposure time ÷ wall time (0–1), when exposures are known.</summary>
    public double? Coverage { get; init; }

    /// <summary>Gaps in the current session (intervals longer than expected).</summary>
    public long Gaps { get; init; }
}

public sealed class RecorderMessageEventArgs(DateTimeOffset timeUtc, string message) : EventArgs
{
    public DateTimeOffset TimeUtc { get; } = timeUtc;

    public string Message { get; } = message;
}

/// <summary>
/// Records frames as JPEG files, unchanged when the source supplies the camera's own JPEG bytes (MJPEG
/// passthrough), decimated to a target rate, into the night's <c>continuous</c> folder (plan §9.6 items 3 and 7).
/// </summary>
/// <remarks>
/// <para>
/// <b>Never stalls capture.</b> <see cref="Offer"/> runs on the caller's (consumer's) thread and only decides
/// and queues; files are written by a background task. When the queue is full the incoming frame is dropped and
/// counted. The caller keeps ownership of the frame: the recorder holds only its (immutable) encoded bytes.
/// </para>
/// <para>
/// <b>Sessions.</b> A session starts with the first kept frame and ends on <see cref="StopAsync"/>, when the schedule
/// ends (dawn) or when the disk guard trips. Each session writes, in the night's <c>logs</c> folder:
/// <c>recording_&lt;id&gt;.json</c> (settings, source, software, start/stop, counts and bytes; rewritten
/// periodically), <c>recording_&lt;id&gt;.csv</c> (one line per frame: timestamp, bytes, exposure, gain) and
/// <c>recording_&lt;id&gt;.log</c>. The id is the first frame's UTC time, <c>yyyyMMdd_HHmmss</c>.
/// </para>
/// <para>
/// <see cref="Offer"/> must be called from one thread at a time; <see cref="StopAsync"/> may run on another thread at the
/// same time (a frame offered while stopping is either written before the session closes or refused). <see cref="Stats"/>
/// may be read from any thread.
/// </para>
/// </remarks>
public sealed class ContinuousRecorder : IFrameRecorder, IAsyncDisposable
{
    private const int MaxConsecutiveWriteErrors = 10;

    private readonly RecorderOptions _options;
    private readonly TimeProvider _time;
    private readonly IDiskSpaceProvider _disk;
    private readonly RecordingLayout _layout;
    private readonly FrameDecimator _decimator;
    private readonly IRecordingSchedule _schedule;
    private readonly long _minFreeBytes;
    private readonly Channel<WorkItem> _queue = Channel.CreateUnbounded<WorkItem>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true, AllowSynchronousContinuations = false });

    private readonly Lock _statsGate = new();

    // Makes Offer and the start of StopAsync mutually exclusive, so a frame offered while stopping is either queued
    // before the final CloseSession (and written) or refused; it can never open a session after the stop.
    private readonly Lock _offerGate = new();
    private readonly Task _writer;
    private RecorderStats _stats = new();
    private int _queuedFrames;
    private bool _sessionOpen;
    private volatile bool _terminal;
    private int _stopping;

    // Writer-task state.
    private Session? _session;
    private string? _lastName;
    private int _nameSuffix;
    private int _consecutiveErrors;

    public ContinuousRecorder(RecorderOptions options, TimeProvider time, IDiskSpaceProvider? disk = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Root);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.QueueCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MinFreeGb);
        _options = options;
        _time = time;
        _disk = disk ?? DriveDiskSpaceProvider.Instance;
        _layout = new RecordingLayout(Path.GetFullPath(options.Root), time, options.NightRolloverHour);
        _decimator = new FrameDecimator(options.TargetFps);
        _schedule = options.Schedule ?? AlwaysRecordSchedule.Instance;
        _minFreeBytes = (long)(options.MinFreeGb * 1024 * 1024 * 1024);
        _writer = Task.Run(WriteLoopAsync);
    }

    /// <summary>Raised (on the writer's or caller's thread) for session starts and stops, drops, the disk guard and errors.</summary>
    public event EventHandler<RecorderMessageEventArgs>? Message;

    public RecorderOptions Options => _options;

    public RecordingLayout Layout => _layout;

    public RecorderStats Stats
    {
        get
        {
            lock (_statsGate)
            {
                return _stats with { QueueDepth = Volatile.Read(ref _queuedFrames) };
            }
        }
    }

    /// <summary>
    /// Considers one frame: checks the schedule and the target rate, and queues the frame's JPEG bytes for writing.
    /// Never blocks on the disk. The caller still owns (and disposes) <paramref name="frame"/>.
    /// </summary>
    public OfferResult Offer(Frame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        lock (_offerGate)
        {
            return OfferCore(frame);
        }
    }

    private OfferResult OfferCore(Frame frame)
    {
        if (_terminal || Volatile.Read(ref _stopping) != 0)
        {
            return OfferResult.NotRecording;
        }

        var ts = frame.TimestampUtc;
        if (!_schedule.IsActive(ts))
        {
            if (_sessionOpen)
            {
                _sessionOpen = false;
                _queue.Writer.TryWrite(new CloseSession("schedule ended"));
            }

            UpdateStats(s => s with
            {
                State = s.State is RecorderState.Recording or RecorderState.Idle ? RecorderState.Waiting : s.State,
                FramesOutsideSchedule = s.FramesOutsideSchedule + 1,
            });
            return OfferResult.OutsideSchedule;
        }

        if (!_sessionOpen)
        {
            _decimator.Reset();
        }

        if (!_decimator.ShouldKeep(ts))
        {
            UpdateStats(s => s with { FramesSkippedByDecimation = s.FramesSkippedByDecimation + 1 });
            return OfferResult.SkippedByDecimation;
        }

        if (Volatile.Read(ref _queuedFrames) >= _options.QueueCapacity)
        {
            long dropped = 0;
            UpdateStats(s => s with { FramesDropped = dropped = s.FramesDropped + 1 });
            if (dropped == 1 || dropped % 100 == 0)
            {
                LogFromCaller($"Write queue full ({_options.QueueCapacity} frames): dropped frame {frame.Sequence} at {Stamp(ts)} ({dropped} dropped so far).");
            }

            return OfferResult.DroppedQueueFull;
        }

        if (!TryGetJpeg(frame, out var jpeg, out var passthrough))
        {
            return OfferResult.Unencodable;
        }

        if (!_sessionOpen)
        {
            _sessionOpen = true;
            _queue.Writer.TryWrite(new OpenSession(ts, _time.GetUtcNow(), frame.Settings));
        }

        Interlocked.Increment(ref _queuedFrames);
        if (!_queue.Writer.TryWrite(new FrameItem(jpeg, ts, frame.Sequence, frame.Settings, passthrough)))
        {
            Interlocked.Decrement(ref _queuedFrames);
            return OfferResult.NotRecording;
        }

        return OfferResult.Queued;
    }

    /// <summary>Writes what is queued, closes the session and stops. Safe to call more than once.</summary>
    public async Task StopAsync()
    {
        lock (_offerGate)
        {
            if (Interlocked.Exchange(ref _stopping, 1) == 0)
            {
                if (_sessionOpen)
                {
                    _sessionOpen = false;
                    _queue.Writer.TryWrite(new CloseSession("stopped"));
                }

                _queue.Writer.TryComplete();
            }
        }

        await _writer.ConfigureAwait(false);
        UpdateStats(s => s with { State = s.State is RecorderState.DiskFull or RecorderState.Faulted ? s.State : RecorderState.Stopped });
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private bool TryGetJpeg(Frame frame, out ReadOnlyMemory<byte> jpeg, out bool passthrough)
    {
        if (frame.Encoded is { } encoded && IsJpeg(encoded.Span))
        {
            jpeg = encoded;
            passthrough = true;
            return true;
        }

        passthrough = false;
        try
        {
            Cv2.ImEncode(".jpg", frame.Image, out var bytes, [new ImageEncodingParam(ImwriteFlags.JpegQuality, _options.ReencodeQuality)]);
            jpeg = bytes;
            return true;
        }
        catch (Exception ex) when (ex is OpenCVException or InvalidDataException or ObjectDisposedException)
        {
            LogFromCaller($"Could not encode frame {frame.Sequence}: {ex.Message}");
            jpeg = default;
            return false;
        }
    }

    internal static bool IsJpeg(ReadOnlySpan<byte> bytes) => bytes.Length > 4 && bytes[0] == 0xFF && bytes[1] == 0xD8;

    private async Task WriteLoopAsync()
    {
        await foreach (var item in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            switch (item)
            {
                case OpenSession open when !_terminal:
                    if (_session is not null)
                    {
                        await CloseSessionAsync(_session, "restarted").ConfigureAwait(false);
                    }

                    _session = await OpenSessionAsync(open).ConfigureAwait(false);
                    break;

                case CloseSession close when _session is not null:
                    await CloseSessionAsync(_session, close.Reason).ConfigureAwait(false);
                    _session = null;
                    break;

                case LogItem log:
                    _session?.WriteLogLine(log.Line);
                    break;

                case FrameItem frame:
                    try
                    {
                        if (!_terminal && _session is not null)
                        {
                            await WriteFrameAsync(_session, frame).ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        // Counted until written, so the frame being written takes a queue slot too.
                        Interlocked.Decrement(ref _queuedFrames);
                    }

                    break;
            }
        }

        if (_session is not null)
        {
            await CloseSessionAsync(_session, "stopped").ConfigureAwait(false);
            _session = null;
        }
    }

    private async Task WriteFrameAsync(Session session, FrameItem frame)
    {
        var free = _disk.GetAvailableFreeBytes(_layout.Root);
        UpdateStats(s => s with { FreeBytes = free });
        if (free is { } f && f < _minFreeBytes)
        {
            _terminal = true;
            UpdateStats(s => s with { State = RecorderState.DiskFull });
            Log(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Disk guard: {f / 1e9:0.00} GB free on {Path.GetPathRoot(_layout.Root)}, below the {_options.MinFreeGb:0.##} GB minimum. Recording stopped."),
                session);
            await CloseSessionAsync(session, "disk-full").ConfigureAwait(false);
            _session = null;
            return;
        }

        try
        {
            var folder = _layout.EnsureFolder(ProductKind.Continuous, frame.TimestampUtc);
            var name = RecordingLayout.ContinuousFrameFileName(frame.TimestampUtc);
            if (name == _lastName)
            {
                _nameSuffix++;
                name = Path.GetFileNameWithoutExtension(name) + "_" + _nameSuffix.ToString(CultureInfo.InvariantCulture) + ".jpg";
            }
            else
            {
                _lastName = name;
                _nameSuffix = 0;
            }

            var path = Path.Combine(folder, name);
            var temp = path + ".tmp";
            await using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
            {
                await stream.WriteAsync(frame.Jpeg).ConfigureAwait(false);
            }

            File.Move(temp, path, overwrite: true);
            _consecutiveErrors = 0;
            var exposureSeconds = _options.ExposureSeconds(frame.Settings);
            var modeInterval = frame.Settings.FramesPerSecond is > 0 and var fps ? TimeSpan.FromSeconds(1 / fps) : TimeSpan.Zero;
            var minimumInterval = _decimator.Interval > modeInterval ? _decimator.Interval : modeInterval;
            var timing = session.Record(frame, folder, name, exposureSeconds, minimumInterval, _options.GapFactor);
            await session.WriteCsvLineAsync(frame, name, timing).ConfigureAwait(false);
            if (timing.Missing > TimeSpan.Zero)
            {
                Log(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Gap: {timing.Interval!.Value.TotalSeconds:0.000} s between frames before {name} (about {timing.Missing.TotalSeconds:0.000} s missing; {session.Gaps} gaps so far)."),
                    session);
            }

            var coverage = session.Coverage;
            var gaps = session.Gaps;
            var bytes = frame.Jpeg.Length;
            UpdateStats(s => s with
            {
                State = RecorderState.Recording,
                FramesWritten = s.FramesWritten + 1,
                BytesWritten = s.BytesWritten + bytes,
                MinFrameBytes = s.FramesWritten == 0 ? bytes : Math.Min(s.MinFrameBytes, bytes),
                MaxFrameBytes = Math.Max(s.MaxFrameBytes, bytes),
                PassthroughFrames = s.PassthroughFrames + (frame.Passthrough ? 1 : 0),
                ReencodedFrames = s.ReencodedFrames + (frame.Passthrough ? 0 : 1),
                LastFile = path,
                Coverage = coverage,
                Gaps = gaps,
            });

            if (_time.GetUtcNow() - session.LastSidecarUtc >= _options.SidecarInterval)
            {
                await WriteSidecarAsync(session, stopped: false).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _consecutiveErrors++;
            session.WriteErrors++;
            UpdateStats(s => s with { WriteErrors = s.WriteErrors + 1 });
            Log($"Write error for frame {frame.Sequence}: {ex.Message}", session);
            if (_consecutiveErrors >= MaxConsecutiveWriteErrors)
            {
                _terminal = true;
                UpdateStats(s => s with { State = RecorderState.Faulted });
                Log($"{_consecutiveErrors} write errors in a row. Recording stopped.", session);
                await CloseSessionAsync(session, "write-errors").ConfigureAwait(false);
                _session = null;
            }
        }
    }

    private async Task<Session> OpenSessionAsync(OpenSession open)
    {
        var id = open.FirstFrameUtc.UtcDateTime.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var logs = _layout.EnsureFolder(ProductKind.Logs, open.FirstFrameUtc);
        var baseName = Path.Combine(logs, "recording_" + id);
        var session = new Session(id, baseName, open.StartedUtc, open.Settings, _disk.GetAvailableFreeBytes(_layout.Root));
        await session.OpenFilesAsync().ConfigureAwait(false);
        UpdateStats(s => s with { State = RecorderState.Recording, SessionId = id });
        Log(string.Create(
            CultureInfo.InvariantCulture,
            $"Session {id} started: {(_decimator.KeepsAll ? "all frames" : $"{_options.TargetFps:0.###} fps")} to {_layout.GetFolder(ProductKind.Continuous, open.FirstFrameUtc)}; schedule {_schedule.Description}; min free {_options.MinFreeGb:0.##} GB; camera {open.Settings}."),
            session);
        await WriteSidecarAsync(session, stopped: false).ConfigureAwait(false);
        return session;
    }

    private async Task CloseSessionAsync(Session session, string reason)
    {
        session.StopReason = reason;
        session.FreeBytesAtStop = _disk.GetAvailableFreeBytes(_layout.Root);
        Log(string.Create(
            CultureInfo.InvariantCulture,
            $"Session {session.Id} ended ({reason}): {session.FramesWritten} frames, {session.BytesWritten / 1e6:0.0} MB, {session.AverageBytes / 1e6:0.000} MB/frame, {Stats.FramesDropped} dropped, {session.WriteErrors} write errors."),
            session);
        await WriteSidecarAsync(session, stopped: true).ConfigureAwait(false);
        await session.DisposeAsync().ConfigureAwait(false);
        if (!_terminal)
        {
            UpdateStats(s => s with { State = Volatile.Read(ref _stopping) != 0 ? RecorderState.Stopped : RecorderState.Waiting });
        }
    }

    private async Task WriteSidecarAsync(Session session, bool stopped)
    {
        var now = _time.GetUtcNow();
        session.LastSidecarUtc = now;
        var stats = Stats;
        var info = new RecordingSessionInfo
        {
            SessionId = session.Id,
            StartedUtc = session.StartedUtc,
            StoppedUtc = stopped ? now : null,
            StopReason = stopped ? session.StopReason : null,
            UpdatedUtc = now,
            Source = _options.Source,
            Software = _options.Software,
            CameraAtStart = session.CameraAtStart,
            CameraLatest = session.CameraLatest,
            TargetFps = _options.TargetFps,
            Schedule = _schedule.Description,
            MinFreeGb = _options.MinFreeGb,
            Root = _layout.Root,
            Folders = [.. session.Folders],
            CsvFile = Path.GetFileName(session.CsvPath),
            LogFile = Path.GetFileName(session.LogPath),
            FirstFrameUtc = session.FirstFrameUtc,
            LastFrameUtc = session.LastFrameUtc,
            FirstFile = session.FirstFile,
            LastFile = session.LastFile,
            FramesWritten = session.FramesWritten,
            BytesWritten = session.BytesWritten,
            MinFrameBytes = session.FramesWritten > 0 ? session.MinBytes : null,
            MaxFrameBytes = session.FramesWritten > 0 ? session.MaxBytes : null,
            AverageFrameBytes = session.FramesWritten > 0 ? Math.Round(session.AverageBytes) : null,
            PassthroughFrames = session.PassthroughFrames,
            ReencodedFrames = session.FramesWritten - session.PassthroughFrames,
            FramesDropped = stats.FramesDropped,
            FramesSkippedByDecimation = stats.FramesSkippedByDecimation,
            WriteErrors = session.WriteErrors,
            FreeBytesAtStart = session.FreeBytesAtStart,
            FreeBytesAtStop = stopped ? session.FreeBytesAtStop : null,
            Coverage = session.Coverage is { } c ? Math.Round(c, 4) : null,
            ExposureSecondsTotal = Math.Round(session.CoveredSeconds, 3),
            CoverageWallSeconds = Math.Round(session.CoverageWallSeconds, 3),
            FramesWithUnknownExposure = session.UnknownExposureFrames,
            MeanFrameIntervalSeconds = session.FramesWritten > 1 ? Math.Round(session.IntervalTotal.TotalSeconds / (session.FramesWritten - 1), 4) : null,
            Gaps = session.Gaps,
            GapSecondsTotal = Math.Round(session.GapTotal.TotalSeconds, 3),
            LargestGapSeconds = Math.Round(session.LargestGap.TotalSeconds, 3),
        };

        try
        {
            var temp = session.SidecarPath + ".tmp";
            await using (var stream = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(stream, info, SidecarJson.Options).ConfigureAwait(false);
            }

            File.Move(temp, session.SidecarPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"Could not write the session sidecar: {ex.Message}", session);
        }
    }

    private void UpdateStats(Func<RecorderStats, RecorderStats> update)
    {
        lock (_statsGate)
        {
            _stats = update(_stats);
        }
    }

    /// <summary>Logs from the writer task, straight into the session's log file.</summary>
    private void Log(string message, Session? session)
    {
        var now = _time.GetUtcNow();
        UpdateStats(s => s with { LastMessage = message });
        session?.WriteLogLine($"{Stamp(now)}  {message}");
        Message?.Invoke(this, new RecorderMessageEventArgs(now, message));
    }

    /// <summary>Logs from <see cref="Offer"/>'s thread: the line is queued so the writer puts it in the session log.</summary>
    private void LogFromCaller(string message)
    {
        var now = _time.GetUtcNow();
        UpdateStats(s => s with { LastMessage = message });
        _queue.Writer.TryWrite(new LogItem($"{Stamp(now)}  {message}"));
        Message?.Invoke(this, new RecorderMessageEventArgs(now, message));
    }

    private static string Stamp(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private abstract record WorkItem;

    private sealed record OpenSession(DateTimeOffset FirstFrameUtc, DateTimeOffset StartedUtc, CameraSettings Settings) : WorkItem;

    private sealed record CloseSession(string Reason) : WorkItem;

    private sealed record LogItem(string Line) : WorkItem;

    private readonly record struct FrameTiming(TimeSpan? Interval, double? ExposureSeconds, TimeSpan Missing);

    private sealed record FrameItem(ReadOnlyMemory<byte> Jpeg, DateTimeOffset TimestampUtc, long Sequence, CameraSettings Settings, bool Passthrough) : WorkItem;

    /// <summary>The writer's per-session state and open files.</summary>
    private sealed class Session(string id, string basePath, DateTimeOffset startedUtc, CameraSettings camera, long? freeAtStart) : IAsyncDisposable
    {
        public const string CsvHeader = "timestamp_utc,sequence,file,bytes,exposure,gain,auto_exposure,encoding,exposure_s,interval_ms,gap_ms";

        private StreamWriter? _csv;
        private StreamWriter? _log;

        public string Id { get; } = id;

        public string SidecarPath { get; } = basePath + ".json";

        public string CsvPath { get; } = basePath + ".csv";

        public string LogPath { get; } = basePath + ".log";

        public DateTimeOffset StartedUtc { get; } = startedUtc;

        public CameraSettings CameraAtStart { get; } = camera;

        public CameraSettings CameraLatest { get; private set; } = camera;

        public long? FreeBytesAtStart { get; } = freeAtStart;

        public long? FreeBytesAtStop { get; set; }

        public DateTimeOffset LastSidecarUtc { get; set; }

        public string? StopReason { get; set; }

        public List<string> Folders { get; } = [];

        public long FramesWritten { get; private set; }

        public long BytesWritten { get; private set; }

        public long MinBytes { get; private set; } = long.MaxValue;

        public long MaxBytes { get; private set; }

        public long PassthroughFrames { get; private set; }

        public long WriteErrors { get; set; }

        public double AverageBytes => FramesWritten > 0 ? (double)BytesWritten / FramesWritten : 0;

        public DateTimeOffset? FirstFrameUtc { get; private set; }

        public DateTimeOffset? LastFrameUtc { get; private set; }

        public string? FirstFile { get; private set; }

        public string? LastFile { get; private set; }

        public async Task OpenFilesAsync()
        {
            var csvExists = File.Exists(CsvPath);
            _csv = new StreamWriter(CsvPath, append: true, new UTF8Encoding(false));
            _log = new StreamWriter(LogPath, append: true, new UTF8Encoding(false)) { AutoFlush = true };
            if (!csvExists)
            {
                await _csv.WriteLineAsync(CsvHeader).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Adds a written frame. Returns the interval since the previous written frame, its exposure in seconds
        /// (if known) and the missing time if the interval counts as a gap (else zero).
        /// </summary>
        public FrameTiming Record(FrameItem frame, string folder, string name, double? exposureSeconds, TimeSpan minimumInterval, double gapFactor)
        {
            if (Folders.Count == 0 || Folders[^1] != folder)
            {
                Folders.Add(folder);
            }

            TimeSpan? interval = null;
            var missing = TimeSpan.Zero;
            if (LastFrameUtc is { } previous)
            {
                var gap = frame.TimestampUtc - previous;
                interval = gap;
                IntervalTotal += gap;

                // Coverage: the previous frame's exposure over the time until this frame.
                if (_previousExposureSeconds is { } prevExposure)
                {
                    CoveredSeconds += Math.Min(prevExposure, gap.TotalSeconds);
                    CoverageWallSeconds += gap.TotalSeconds;
                }

                // Expected spacing: the longest of the minimum (decimation or mode rate) and the exposure itself.
                var expected = TimeSpan.FromSeconds(Math.Max(minimumInterval.TotalSeconds, _previousExposureSeconds ?? 0));
                if (expected > TimeSpan.Zero && gap > expected * gapFactor)
                {
                    missing = gap - expected;
                    Gaps++;
                    GapTotal += missing;
                    LargestGap = missing > LargestGap ? missing : LargestGap;
                }
            }

            if (exposureSeconds is null)
            {
                UnknownExposureFrames++;
            }

            _previousExposureSeconds = exposureSeconds;
            var bytes = frame.Jpeg.Length;
            FramesWritten++;
            BytesWritten += bytes;
            MinBytes = Math.Min(MinBytes, bytes);
            MaxBytes = Math.Max(MaxBytes, bytes);
            PassthroughFrames += frame.Passthrough ? 1 : 0;
            FirstFrameUtc ??= frame.TimestampUtc;
            FirstFile ??= name;
            LastFrameUtc = frame.TimestampUtc;
            LastFile = name;
            CameraLatest = frame.Settings;
            return new FrameTiming(interval, exposureSeconds, missing);
        }

        private double? _previousExposureSeconds;

        public double CoveredSeconds { get; private set; }

        public double CoverageWallSeconds { get; private set; }

        /// <summary>Exposure time ÷ wall time over the intervals whose exposure is known; null if none are.</summary>
        public double? Coverage => CoverageWallSeconds > 0 ? CoveredSeconds / CoverageWallSeconds : null;

        public TimeSpan IntervalTotal { get; private set; }

        public long Gaps { get; private set; }

        public TimeSpan GapTotal { get; private set; }

        public TimeSpan LargestGap { get; private set; }

        public long UnknownExposureFrames { get; private set; }

        public async Task WriteCsvLineAsync(FrameItem frame, string name, FrameTiming timing)
        {
            var s = frame.Settings;
            var line = string.Join(
                ',',
                Stamp(frame.TimestampUtc),
                frame.Sequence.ToString(CultureInfo.InvariantCulture),
                name,
                frame.Jpeg.Length.ToString(CultureInfo.InvariantCulture),
                s.Exposure?.ToString("0.###", CultureInfo.InvariantCulture) ?? string.Empty,
                s.Gain?.ToString("0.###", CultureInfo.InvariantCulture) ?? string.Empty,
                s.AutoExposure is { } auto ? (auto ? "1" : "0") : string.Empty,
                frame.Passthrough ? "passthrough" : "reencoded",
                timing.ExposureSeconds?.ToString("0.#####", CultureInfo.InvariantCulture) ?? string.Empty,
                timing.Interval?.TotalMilliseconds.ToString("0.#", CultureInfo.InvariantCulture) ?? string.Empty,
                timing.Missing > TimeSpan.Zero ? timing.Missing.TotalMilliseconds.ToString("0.#", CultureInfo.InvariantCulture) : string.Empty);
            await _csv!.WriteLineAsync(line).ConfigureAwait(false);
            await _csv.FlushAsync().ConfigureAwait(false);
        }

        public void WriteLogLine(string line)
        {
            try
            {
                _log?.WriteLine(line);
            }
            catch (IOException)
            {
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_csv is not null)
            {
                await _csv.DisposeAsync().ConfigureAwait(false);
                _csv = null;
            }

            if (_log is not null)
            {
                await _log.DisposeAsync().ConfigureAwait(false);
                _log = null;
            }
        }
    }
}

/// <summary>The per-session sidecar, <c>logs\recording_&lt;id&gt;.json</c>.</summary>
public sealed record RecordingSessionInfo
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public string Kind { get; init; } = "continuous";

    public required string SessionId { get; init; }

    /// <summary>When the session started (recorder clock).</summary>
    public required DateTimeOffset StartedUtc { get; init; }

    /// <summary>Null while recording; the sidecar is rewritten periodically.</summary>
    public DateTimeOffset? StoppedUtc { get; init; }

    /// <summary>"stopped", "schedule ended", "disk-full" or "write-errors".</summary>
    public string? StopReason { get; init; }

    public DateTimeOffset UpdatedUtc { get; init; }

    public required SourceInfo Source { get; init; }

    public required SoftwareInfo Software { get; init; }

    /// <summary>Camera settings carried by the first frame of the session.</summary>
    public CameraSettings? CameraAtStart { get; init; }

    /// <summary>Camera settings carried by the latest frame written.</summary>
    public CameraSettings? CameraLatest { get; init; }

    /// <summary>Frames per second kept; zero or less means every frame.</summary>
    public double TargetFps { get; init; }

    public string? Schedule { get; init; }

    public double MinFreeGb { get; init; }

    public string? Root { get; init; }

    /// <summary>The <c>continuous</c> folders written to (more than one if the session crossed the night rollover).</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];

    public string? CsvFile { get; init; }

    public string? LogFile { get; init; }

    public DateTimeOffset? FirstFrameUtc { get; init; }

    public DateTimeOffset? LastFrameUtc { get; init; }

    public string? FirstFile { get; init; }

    public string? LastFile { get; init; }

    public long FramesWritten { get; init; }

    public long BytesWritten { get; init; }

    public long? MinFrameBytes { get; init; }

    public long? MaxFrameBytes { get; init; }

    public double? AverageFrameBytes { get; init; }

    /// <summary>Frames stored as the camera's own JPEG bytes, unchanged.</summary>
    public long PassthroughFrames { get; init; }

    /// <summary>Frames that had no JPEG bytes and were encoded by the recorder.</summary>
    public long ReencodedFrames { get; init; }

    /// <summary>Frames dropped because the write queue was full (recorder lifetime).</summary>
    public long FramesDropped { get; init; }

    public long FramesSkippedByDecimation { get; init; }

    public long WriteErrors { get; init; }

    public long? FreeBytesAtStart { get; init; }

    public long? FreeBytesAtStop { get; init; }

    /// <summary>
    /// Fraction of the time the sky was being exposed: Σ exposure ÷ wall time, over the intervals whose exposure
    /// is known (manual exposure). 1 = no dead time; decimation, drops and short exposures lower it.
    /// </summary>
    public double? Coverage { get; init; }

    public double ExposureSecondsTotal { get; init; }

    /// <summary>The wall time <see cref="Coverage"/> is measured over.</summary>
    public double CoverageWallSeconds { get; init; }

    /// <summary>Frames whose exposure time isn't known (auto exposure), left out of <see cref="Coverage"/>.</summary>
    public long FramesWithUnknownExposure { get; init; }

    public double? MeanFrameIntervalSeconds { get; init; }

    /// <summary>
    /// Intervals longer than <see cref="RecorderOptions.GapFactor"/> × the expected one (the exposure, mode rate or
    /// decimation interval, whichever is longest): dropped frames or camera hiccups. Each is in the log and the CSV.
    /// </summary>
    public long Gaps { get; init; }

    /// <summary>Time missing in gaps (interval − expected, summed).</summary>
    public double GapSecondsTotal { get; init; }

    public double LargestGapSeconds { get; init; }

    public static async Task<RecordingSessionInfo> ReadAsync(string path, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<RecordingSessionInfo>(stream, SidecarJson.Options, ct).ConfigureAwait(false)
            ?? throw new InvalidDataException($"Empty session sidecar: {path}");
    }
}
