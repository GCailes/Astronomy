using System.Globalization;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkyCam.App.Services;
using SkyCam.Core;
using SkyCam.Core.Recording;
using SkyCam.Core.Sources;
using SkyCam.Core.Storage;
using SkyCam.Presentation;

namespace SkyCam.App.ViewModels;

/// <summary>Where frames come from.</summary>
public enum SourceKind
{
    Webcam,

    /// <summary>A webcam through FlashCap, recording the camera's own MJPEG bytes (passthrough).</summary>
    FlashCap,
    Replay,
    Simulator,
}

/// <summary>
/// Source picker, start/stop and a throttled live view. Talks to capture only through
/// <see cref="IFrameSourceFactory"/> / <see cref="IFrameSource"/>.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private static readonly TimeSpan StatsInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan FpsWindow = TimeSpan.FromSeconds(2);

    private readonly IFrameSourceFactory _factory;
    private readonly IFileDialogService _dialogs;
    private readonly IFramePreviewRenderer _preview;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;

    private IFrameSource? _source;
    private ICameraControl? _control;
    private CancellationTokenSource? _consumerCts;
    private Task? _consumer;
    private int _previewPending;
    private Task? _disposeTask;
    private volatile ContinuousRecorder? _recorder;
    private Task _recorderTransition = Task.CompletedTask;

    public MainViewModel(IFrameSourceFactory factory, IFileDialogService dialogs, IFramePreviewRenderer preview, TimeProvider time)
    {
        _factory = factory;
        _dialogs = dialogs;
        _preview = preview;
        _time = time;
        _ui = SynchronizationContext.Current ?? new SynchronizationContext();
    }

    public IReadOnlyList<CaptureBackend> Backends { get; } = Enum.GetValues<CaptureBackend>();

    public IReadOnlyList<double> PreviewRates { get; } = [1, 2, 3, 5];

    [ObservableProperty]
    public partial SourceKind Kind { get; set; } = SourceKind.Webcam;

    /// <summary>The Simulator link channel (the Simulator app serves "default" unless told otherwise).</summary>
    [ObservableProperty]
    public partial string SimulatorChannel { get; set; } = "default";

    [ObservableProperty]
    public partial int DeviceIndex { get; set; }

    [ObservableProperty]
    public partial CaptureBackend Backend { get; set; } = CaptureBackend.DShow;

    [ObservableProperty]
    public partial int RequestedWidth { get; set; } = 3840;

    [ObservableProperty]
    public partial int RequestedHeight { get; set; } = 2160;

    [ObservableProperty]
    public partial string RequestedFourCC { get; set; } = "MJPG";

    /// <summary>FlashCap device: a name (exact, else contained) or, if it is a number, a DirectShow index.</summary>
    [ObservableProperty]
    public partial string FlashCapDevice { get; set; } = "HD USB CAMERA";

    /// <summary>Record frames to disk while the source runs.</summary>
    [ObservableProperty]
    public partial bool IsRecording { get; set; }

    [ObservableProperty]
    public partial string RecordRoot { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "SkyCam", "recordings");

    /// <summary>Frames per second to record; 0 (the default) records every frame. Decimating leaves gaps.</summary>
    [ObservableProperty]
    public partial double RecordFps { get; set; }

    [ObservableProperty]
    public partial double RecordMinFreeGb { get; set; } = 20;

    [ObservableProperty]
    public partial string RecordStatus { get; set; } = "Not recording";

    [ObservableProperty]
    public partial string ReplayPath { get; set; } = string.Empty;

    /// <summary>1 = real time; 0 = as fast as possible.</summary>
    [ObservableProperty]
    public partial double ReplaySpeed { get; set; } = 1;

    [ObservableProperty]
    public partial bool ReplayLoop { get; set; } = true;

    /// <summary>Frame spacing for image folders without timestamps in their file names.</summary>
    [ObservableProperty]
    public partial double ReplayIntervalSeconds { get; set; } = 1;

    [ObservableProperty]
    public partial double PreviewFps { get; set; } = 3;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand))]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "Stopped";

    [ObservableProperty]
    public partial string SourceName { get; set; } = "-";

    [ObservableProperty]
    public partial double MeasuredFps { get; set; }

    [ObservableProperty]
    public partial long FramesReceived { get; set; }

    [ObservableProperty]
    public partial long DroppedFrames { get; set; }

    [ObservableProperty]
    public partial string AppliedSettings { get; set; } = "-";

    [ObservableProperty]
    public partial string LastFrameTime { get; set; } = "-";

    [ObservableProperty]
    public partial ImageSource? LiveImage { get; set; }

    /// <summary>True while the running source accepts camera commands (webcam, Simulator).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCameraCommand), nameof(ReadBackCameraCommand))]
    public partial bool CameraControlAvailable { get; set; }

    [ObservableProperty]
    public partial bool CameraAutoExposure { get; set; }

    /// <summary>Exposure in the driver's units (DirectShow and the Simulator's webcam profile: log₂ seconds).</summary>
    [ObservableProperty]
    public partial double CameraExposure { get; set; } = -5;

    [ObservableProperty]
    public partial double CameraGain { get; set; }

    [ObservableProperty]
    public partial string ExposureRange { get; set; } = "-";

    [ObservableProperty]
    public partial string GainRange { get; set; } = "-";

    [RelayCommand]
    private void BrowseReplayFile()
    {
        var path = _dialogs.PickFile("Choose a video", "Video files|*.mp4;*.avi;*.mkv;*.mov;*.mjpeg|All files|*.*");
        if (path is not null)
        {
            ReplayPath = path;
            Kind = SourceKind.Replay;
        }
    }

    [RelayCommand]
    private void BrowseReplayFolder()
    {
        var path = _dialogs.PickFolder("Choose a folder of images");
        if (path is not null)
        {
            ReplayPath = path;
            Kind = SourceKind.Replay;
        }
    }

    [RelayCommand]
    private void BrowseRecordRoot()
    {
        var path = _dialogs.PickFolder("Choose the recordings folder");
        if (path is not null)
        {
            RecordRoot = path;
        }
    }

    partial void OnIsRecordingChanged(bool value)
    {
        if (value)
        {
            if (_source is { } source)
            {
                _ = ChainRecorderTransition(() => StartRecorderAsync(source));
            }
            else
            {
                RecordStatus = "Will record when the source starts";
            }
        }
        else
        {
            _ = ChainRecorderTransition(StopRecorderAsync);
        }
    }

    /// <summary>Runs recorder starts and stops one after another, so quick toggles can't overlap.</summary>
    private Task ChainRecorderTransition(Func<Task> next)
    {
        _recorderTransition = _recorderTransition.ContinueWith(_ => next(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext()).Unwrap();
        return _recorderTransition;
    }

    private Task StartRecorderAsync(IFrameSource source)
    {
        if (_recorder is not null || !IsRecording)
        {
            return Task.CompletedTask;
        }

        try
        {
            var recorder = new ContinuousRecorder(
                new RecorderOptions
                {
                    Root = RecordRoot.Trim().Trim('"'),
                    TargetFps = RecordFps,
                    MinFreeGb = RecordMinFreeGb,
                    Source = new SourceInfo(source.Name, Kind.ToString().ToLowerInvariant()),
                    Software = SoftwareInfo.FromAssembly(typeof(MainViewModel).Assembly),
                },
                _time);
            recorder.Message += (_, e) => _ui.Post(_ => Status = $"Recorder: {e.Message}", null);
            _recorder = recorder;
            RecordStatus = $"Recording to {recorder.Layout.GetFolder(ProductKind.Continuous)}";
        }
        catch (Exception ex)
        {
            IsRecording = false;
            RecordStatus = $"Could not record: {ex.Message}";
        }

        return Task.CompletedTask;
    }

    private async Task StopRecorderAsync()
    {
        var recorder = _recorder;
        _recorder = null;
        if (recorder is null)
        {
            return;
        }

        await recorder.StopAsync().ConfigureAwait(true);
        RecordStatus = "Stopped. " + FormatRecorderStats(recorder.Stats);
    }

    internal static string FormatRecorderStats(RecorderStats s) => string.Create(
        CultureInfo.InvariantCulture,
        $"{s.State}: {s.FramesWritten} frames, {s.BytesWritten / 1e6:0.0} MB, {s.AverageFrameBytes / 1e6:0.000} MB/frame, coverage {(s.Coverage is { } c ? $"{c:P0}" : "?")}, gaps {s.Gaps}, free {(s.FreeBytes is { } f ? $"{f / 1e9:0.0} GB" : "?")}, dropped {s.FramesDropped}{(s.WriteErrors > 0 ? $", write errors {s.WriteErrors}" : "")}");

    [RelayCommand(CanExecute = nameof(CanStart))]
    public async Task StartAsync()
    {
        IFrameSource? source = null;
        try
        {
            source = _factory.Create(BuildRequest());
            IsRunning = true;
            Status = "Starting…";
            SourceName = source.Name;
            FramesReceived = 0;
            DroppedFrames = 0;
            MeasuredFps = 0;
            AppliedSettings = "-";
            LastFrameTime = "-";

            await Task.Run(() => source.StartAsync(CancellationToken.None)).ConfigureAwait(true);

            SourceName = source.Name;
            _source = source;
            if (IsRecording)
            {
                await ChainRecorderTransition(() => StartRecorderAsync(source)).ConfigureAwait(true);
            }

            _consumerCts = new CancellationTokenSource();
            var token = _consumerCts.Token;
            _consumer = Task.Run(() => ConsumeAsync(source, token), CancellationToken.None);
            Status = "Running";

            if (source is ICameraControl control && source.Capabilities.SupportsControl)
            {
                _control = control;
                var caps = source.Capabilities;
                ExposureRange = caps.Exposure is { } e ? $"{e.Min:0.###} … {e.Max:0.###}" : "?";
                GainRange = caps.Gain is { } g ? $"{g.Min:0.###} … {g.Max:0.###}" : "?";
                CameraControlAvailable = true;
                await ReadBackCameraAsync().ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            if (source is not null)
            {
                await source.DisposeAsync().ConfigureAwait(true);
            }

            IsRunning = false;
            Status = $"Could not start: {ex.Message}";
        }
    }

    private bool CanStart() => !IsRunning;

    [RelayCommand(CanExecute = nameof(IsRunning))]
    public async Task StopAsync()
    {
        await StopCoreAsync().ConfigureAwait(true);
        Status = "Stopped";
    }

    /// <summary>Stops the source. Safe to call more than once: later calls share the first stop.</summary>
    public ValueTask DisposeAsync() => new(_disposeTask ??= StopCoreAsync());

    /// <summary>Sends the exposure / gain fields to the camera and shows what it accepted.</summary>
    [RelayCommand(CanExecute = nameof(CameraControlAvailable))]
    public async Task ApplyCameraAsync()
    {
        if (_control is not { } control)
        {
            return;
        }

        try
        {
            var applied = await control.ApplyAsync(new CameraSettings
            {
                AutoExposure = CameraAutoExposure,
                Exposure = CameraAutoExposure ? null : CameraExposure,
                Gain = CameraGain,
            }).ConfigureAwait(true);
            ShowCameraSettings(applied);
            Status = $"Camera accepted: {applied}";
        }
        catch (Exception ex)
        {
            Status = $"Camera command failed: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CameraControlAvailable))]
    public async Task ReadBackCameraAsync()
    {
        if (_control is not { } control)
        {
            return;
        }

        try
        {
            ShowCameraSettings(await control.ReadBackAsync().ConfigureAwait(true));
        }
        catch (Exception ex)
        {
            Status = $"Camera read-back failed: {ex.Message}";
        }
    }

    private void ShowCameraSettings(CameraSettings settings)
    {
        CameraAutoExposure = settings.AutoExposure ?? CameraAutoExposure;
        CameraExposure = settings.Exposure ?? CameraExposure;
        CameraGain = settings.Gain ?? CameraGain;
    }

    private async Task StopCoreAsync()
    {
        var source = _source;
        _source = null;
        _control = null;
        CameraControlAvailable = false;
        if (source is not null)
        {
            await source.StopAsync().ConfigureAwait(true);
        }

        if (_consumerCts is not null)
        {
            await _consumerCts.CancelAsync().ConfigureAwait(true);
        }

        if (_consumer is not null)
        {
            await _consumer.ConfigureAwait(true);
        }

        _consumerCts?.Dispose();
        await ChainRecorderTransition(StopRecorderAsync).ConfigureAwait(true);
        _consumerCts = null;
        _consumer = null;

        if (source is not null)
        {
            await source.DisposeAsync().ConfigureAwait(true);
        }

        IsRunning = false;
    }

    private SourceRequest BuildRequest()
    {
        if (Kind == SourceKind.Simulator)
        {
            return new SimulatorSourceRequest(string.IsNullOrWhiteSpace(SimulatorChannel) ? "default" : SimulatorChannel.Trim());
        }

        if (Kind == SourceKind.FlashCap)
        {
            var device = FlashCapDevice.Trim();
            var isIndex = int.TryParse(device, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index);
            return new FlashCapSourceRequest(
                isIndex ? null : device,
                isIndex ? index : null,
                RequestedWidth > 0 ? RequestedWidth : 3840,
                RequestedHeight > 0 ? RequestedHeight : 2160);
        }

        if (Kind == SourceKind.Webcam)
        {
            return new WebcamSourceRequest(
                DeviceIndex,
                Backend,
                new CameraSettings
                {
                    Width = RequestedWidth > 0 ? RequestedWidth : null,
                    Height = RequestedHeight > 0 ? RequestedHeight : null,
                    FourCC = RequestedFourCC.Trim() is { Length: 4 } f ? f.ToUpperInvariant() : null,
                });
        }

        if (string.IsNullOrWhiteSpace(ReplayPath))
        {
            throw new InvalidOperationException("Choose a video file or image folder to replay.");
        }

        return new ReplaySourceRequest(new ReplayOptions
        {
            Path = ReplayPath.Trim().Trim('"'),
            Speed = ReplaySpeed,
            Loop = ReplayLoop,
            FrameInterval = TimeSpan.FromSeconds(ReplayIntervalSeconds > 0 ? ReplayIntervalSeconds : 1),
            FullPolicy = Core.Pipeline.FullChannelPolicy.DropOldest,
        });
    }

    /// <summary>Runs on a worker thread: counts every frame, previews a few, disposes all of them.</summary>
    private async Task ConsumeAsync(IFrameSource source, CancellationToken ct)
    {
        var arrivals = new Queue<long>();
        long frames = 0;
        long lastPreview = 0;
        long lastStats = 0;
        CameraSettings? lastSettings = null;
        var lastStamp = default(DateTimeOffset);
        string? endMessage = null;

        try
        {
            await foreach (var frame in source.Frames.ReadAllAsync(ct).ConfigureAwait(false))
            {
                using (frame)
                {
                    frames++;
                    _recorder?.Offer(frame);
                    var now = _time.GetTimestamp();
                    arrivals.Enqueue(now);
                    while (arrivals.Count > 1 && _time.GetElapsedTime(arrivals.Peek(), now) > FpsWindow)
                    {
                        arrivals.Dequeue();
                    }

                    var previewInterval = TimeSpan.FromSeconds(1.0 / Math.Clamp(PreviewFps, 0.5, 10));
                    if ((lastPreview == 0 || _time.GetElapsedTime(lastPreview, now) >= previewInterval)
                        && Interlocked.CompareExchange(ref _previewPending, 1, 0) == 0)
                    {
                        lastPreview = now;
                        var prepared = _preview.Prepare(frame.Image);
                        _ui.Post(_ => ShowPreview(prepared), null);
                    }

                    if (lastStats == 0 || _time.GetElapsedTime(lastStats, now) >= StatsInterval)
                    {
                        lastStats = now;
                        PostStats(source, frames, arrivals, frame.Settings, frame.TimestampUtc);
                    }

                    lastSettings = frame.Settings;
                    lastStamp = frame.TimestampUtc;
                }
            }

            endMessage = ct.IsCancellationRequested ? null : "Source finished";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            endMessage = $"Source error: {ex.Message}";
        }
        finally
        {
            if (lastSettings is not null)
            {
                PostStats(source, frames, arrivals, lastSettings, lastStamp);
            }
        }

        if (endMessage is not null)
        {
            _ui.Post(_ => _ = OnSourceEndedAsync(endMessage), null);
        }
    }

    private async Task OnSourceEndedAsync(string message)
    {
        if (_disposeTask is not null)
        {
            return; // shutting down; DisposeAsync owns the stop.
        }

        await StopCoreAsync().ConfigureAwait(true);
        Status = message;
    }

    private void ShowPreview(OpenCvSharp.Mat prepared)
    {
        try
        {
            LiveImage = _preview.Render(prepared);
        }
        catch (Exception ex)
        {
            Status = $"Preview error: {ex.Message}";
        }
        finally
        {
            prepared.Dispose();
            Volatile.Write(ref _previewPending, 0);
        }
    }

    private void PostStats(IFrameSource source, long frames, Queue<long> arrivals, CameraSettings applied, DateTimeOffset timestampUtc)
    {
        var fps = arrivals.Count > 1
            ? (arrivals.Count - 1) / _time.GetElapsedTime(arrivals.Peek(), arrivals.Last()).TotalSeconds
            : 0;
        var dropped = source.DroppedFrames;
        var settings = applied.ToString();
        var stamp = timestampUtc.ToString("yyyy-MM-dd HH:mm:ss.fff 'UTC'", CultureInfo.InvariantCulture);
        var recorder = _recorder;
        var recorderText = recorder is null ? null : FormatRecorderStats(recorder.Stats);
        _ui.Post(
            _ =>
            {
                FramesReceived = frames;
                MeasuredFps = double.IsFinite(fps) ? Math.Round(fps, 2) : 0;
                DroppedFrames = dropped;
                AppliedSettings = settings;
                LastFrameTime = stamp;
                if (recorder is not null)
                {
                    RecordStatus = recorderText!;
                }
            },
            null);
    }

    /// <summary>Applies options given on the command line (see <see cref="AppOptions"/>).</summary>
    public void ApplyStartupOptions(AppOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.Replay))
        {
            ReplayPath = Path.GetFullPath(options.Replay);
            Kind = SourceKind.Replay;
        }

        if (options.Speed is { } speed)
        {
            ReplaySpeed = speed;
        }

        if (options.Device is { } device)
        {
            DeviceIndex = device;
            if (string.IsNullOrWhiteSpace(options.Replay))
            {
                Kind = SourceKind.Webcam;
            }
        }

        if (options.Backend is { } backend)
        {
            Backend = backend;
        }

        if (!string.IsNullOrWhiteSpace(options.Channel))
        {
            SimulatorChannel = options.Channel;
        }

        if (options.Source is { } kind)
        {
            Kind = kind;
        }

        if (!string.IsNullOrWhiteSpace(options.FlashCapDevice))
        {
            FlashCapDevice = options.FlashCapDevice;
        }

        if (!string.IsNullOrWhiteSpace(options.RecordRoot))
        {
            RecordRoot = Path.GetFullPath(options.RecordRoot);
        }

        if (options.RecordFps is { } recordFps)
        {
            RecordFps = recordFps;
        }

        if (options.MinFreeGb is { } minFree)
        {
            RecordMinFreeGb = minFree;
        }

        if (options.Record)
        {
            IsRecording = true;
        }
    }
}
