using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkyCam.App.Services;
using SkyCam.Core;
using SkyCam.Core.Devices;
using SkyCam.Core.Recording;
using SkyCam.Core.Sources;
using SkyCam.Core.Storage;
using SkyCam.Presentation;

namespace SkyCam.App.ViewModels;

/// <summary>Where frames come from.</summary>
public enum SourceKind
{
    /// <summary>A connected camera, read with the chosen <see cref="CaptureMethod"/>.</summary>
    Camera,
    Replay,
    Simulator,
}

/// <summary>An entry in the exposure drop-down: the driver step and roughly how long it is.</summary>
public sealed record ExposureStep(double Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Where the run is. Only <see cref="Stopped"/> means the device is released.</summary>
public enum RunState
{
    Stopped,

    /// <summary>The source is opening (a 4K webcam can take seconds to over a minute). Stop cancels it.</summary>
    Starting,
    Running,

    /// <summary>Stop was pressed (or the window closed); waiting for the source to release the device.</summary>
    Stopping,
}

/// <summary>
/// Source picker, start/stop and a throttled live view. Talks to capture only through
/// <see cref="IFrameSourceFactory"/> / <see cref="IFrameSource"/>.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private static readonly TimeSpan StatsInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan FpsWindow = TimeSpan.FromSeconds(2);

    /// <summary>How long a stopped source's frame reader may take to finish before it is cancelled.</summary>
    private static readonly TimeSpan ConsumerStopTimeout = TimeSpan.FromSeconds(5);

    private readonly IFrameSourceFactory _factory;
    private readonly IFileDialogService _dialogs;
    private readonly IFramePreviewRenderer _preview;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;

    private IFrameSource? _source;
    private CancellationTokenSource? _startCts;
    private Task _startPhase = Task.CompletedTask;
    private ICameraControl? _control;
    private CancellationTokenSource? _consumerCts;
    private Task? _consumer;
    private int _previewPending;
    private Task? _disposeTask;
    private Task? _stopTask;
    private volatile IFrameRecorder? _recorder;
    private Task _recorderTransition = Task.CompletedTask;

    private readonly ICameraDeviceEnumerator _cameras;
    private readonly ICameraSelectionStore _cameraStore;
    private readonly IRecorderFactory _recorders;
    private IReadOnlyList<CameraDevice> _cameraDevices = [];
    private Task _cameraRefresh = Task.CompletedTask;
    private bool _camerasListed;
    private bool _updatingCameras;
    private string? _startupCameraSpec;
    private CameraPreferences _preferences;
    private bool _savingSuppressed;
    private bool _updatingModes;
    private string? _modesCameraKey;
    private (int? Width, int? Height)? _startupSize;
    private double _exposureOffset;

    public MainViewModel(
        IFrameSourceFactory factory,
        IFileDialogService dialogs,
        IFramePreviewRenderer preview,
        TimeProvider time,
        ICameraDeviceEnumerator cameras,
        ICameraSelectionStore cameraStore,
        IRecorderFactory recorders,
        ILiveSettingsStore? liveSettings = null)
    {
        _factory = factory;
        _dialogs = dialogs;
        _preview = preview;
        _time = time;
        _cameras = cameras;
        _cameraStore = cameraStore;
        _recorders = recorders;
        _ui = SynchronizationContext.Current ?? new SynchronizationContext();
        _preferences = cameraStore.Load();
        if (Enum.TryParse<CaptureMethod>(_preferences.CaptureMethod, ignoreCase: true, out var saved) && Enum.IsDefined(saved))
        {
            WithoutSaving(() => CaptureMethod = saved);
        }

        LoadLiveSettings(liveSettings);
    }

    /// <summary>The Capture method drop-down (under Advanced).</summary>
    public IReadOnlyList<CaptureMethodChoice> CaptureMethods { get; } = CaptureMethodChoice.All;

    /// <summary>How the camera is read; Standard (FlashCap, the camera's own JPEGs) unless changed under Advanced.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecordToolTip), nameof(CaptureMethodNote))]
    public partial CaptureMethod CaptureMethod { get; set; } = CaptureMethod.Standard;

    /// <summary>The Advanced expander under the camera (collapsed at start).</summary>
    [ObservableProperty]
    public partial bool IsAdvancedExpanded { get; set; }

    /// <summary>Shown under the camera when a non-default method is chosen (so it isn't forgotten inside the collapsed expander).</summary>
    public string CaptureMethodNote => CaptureMethod == CaptureMethod.Standard
        ? string.Empty
        : $"Capture method: {CaptureMethodChoice.For(CaptureMethod).Title} (see Advanced)";

    /// <summary>The Resolution drop-down: the selected camera's modes, largest first.</summary>
    public ObservableCollection<CameraModeChoice> Modes { get; } = [];

    [ObservableProperty]
    public partial CameraModeChoice? SelectedMode { get; set; }

    /// <summary>Why the Resolution list is empty; empty when all is well.</summary>
    [ObservableProperty]
    public partial string ModeMessage { get; set; } = string.Empty;

    /// <summary>What Record saves with the current source and method.</summary>
    public string RecordToolTip => Kind != SourceKind.Camera
        ? "Record frames to disk while the source runs (as JPEG files)."
        : CaptureMethod == CaptureMethod.Standard
            ? "Record frames to disk while the camera runs. Standard capture saves the camera's own JPEGs unchanged (MJPEG modes)."
            : "Record frames to disk while the camera runs. With an OpenCV method each frame is decoded and re-compressed to JPEG (more CPU than Standard).";

    partial void OnCaptureMethodChanged(CaptureMethod value)
    {
        ShowCameraIndexes();
        SavePreferences(_preferences with { CaptureMethod = value == CaptureMethod.Standard ? null : value.ToString() });
    }

    partial void OnSelectedModeChanged(CameraModeChoice? value)
    {
        if (!_updatingModes && value is not null && SelectedCamera?.Device is { } device)
        {
            SavePreferences(_preferences.WithMode(CameraModeList.PreferenceKey(device), value.ToMode()));
        }
    }

    private void SavePreferences(CameraPreferences preferences)
    {
        _preferences = preferences;
        if (!_savingSuppressed)
        {
            _cameraStore.Save(preferences);
        }
    }

    /// <summary>Changes made by the command line or on loading apply to this run only.</summary>
    private void WithoutSaving(Action change)
    {
        var before = _preferences;
        _savingSuppressed = true;
        try
        {
            change();
        }
        finally
        {
            _savingSuppressed = false;
            _preferences = before;
        }
    }

    /// <summary>The camera drop-down.</summary>
    public ObservableCollection<CameraChoice> Cameras { get; } = [];

    /// <summary>The chosen camera; a "not connected" entry when the remembered camera is missing.</summary>
    [ObservableProperty]
    public partial CameraChoice? SelectedCamera { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCamerasCommand))]
    public partial bool IsRefreshingCameras { get; set; }

    /// <summary>Why the list is empty or the camera can't be used; empty when all is well.</summary>
    [ObservableProperty]
    public partial string CameraMessage { get; set; } = string.Empty;

    partial void OnSelectedCameraChanged(CameraChoice? value)
    {
        CameraMessage = value is { IsConnected: false } ? value.ToolTip : string.Empty;
        if (!_updatingCameras && value is { IsConnected: true })
        {
            SavePreferences(_preferences with { Selection = value.Selection });
        }

        RefreshModes();
    }

    partial void OnKindChanged(SourceKind value) => OnPropertyChanged(nameof(RecordToolTip));

    /// <summary>The backend whose index the picker shows: Standard (FlashCap) opens by DirectShow index.</summary>
    private CaptureBackend PickerBackend => CaptureMethodChoice.BackendOf(CaptureMethod);

    /// <summary>
    /// Fills the Resolution list for the selected camera: the current choice if this is the same camera, else a
    /// <c>--Width/--Height</c> wish (nearest mode), else the camera's remembered mode, else its largest MJPEG mode.
    /// </summary>
    private void RefreshModes()
    {
        var device = SelectedCamera?.Device;
        var key = device is null ? null : CameraModeList.PreferenceKey(device);
        var choices = device is null ? [] : CameraModeList.Build(device.Modes);

        CameraModeChoice? pick = null;
        if (key is not null && key == _modesCameraKey && SelectedMode is { } current)
        {
            pick = CameraModeList.Find(choices, current.ToMode());
        }

        if (pick is null && choices.Count > 0 && _startupSize is { } size)
        {
            _startupSize = null;
            pick = CameraModeList.Nearest(choices, size.Width, size.Height);
            if (pick is not null && ((size.Width is { } w && w != pick.Width) || (size.Height is { } h && h != pick.Height)))
            {
                Status = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{size.Width?.ToString(CultureInfo.InvariantCulture) ?? "?"} × {size.Height?.ToString(CultureInfo.InvariantCulture) ?? "?"} isn't offered by this camera; using the nearest, {pick.Label}.");
            }
        }

        pick ??= key is null ? null : CameraModeList.Find(choices, _preferences.ModeFor(key));
        pick ??= CameraModeList.Default(choices);

        _updatingModes = true;
        try
        {
            Modes.Clear();
            foreach (var c in choices)
            {
                Modes.Add(c);
            }

            SelectedMode = pick;
        }
        finally
        {
            _updatingModes = false;
        }

        _modesCameraKey = key;
        ModeMessage = device is not null && choices.Count == 0
            ? "This camera did not list its resolutions (another app may be using it). Close that app and press Refresh."
            : string.Empty;
    }

    private void ShowCameraIndexes()
    {
        foreach (var c in Cameras)
        {
            c.ShowIndexFor(PickerBackend);
        }
    }

    private bool CanRefreshCameras() => !IsRefreshingCameras;

    /// <summary>Lists the cameras again (also run when Windows reports a device was added or removed).</summary>
    [RelayCommand(CanExecute = nameof(CanRefreshCameras))]
    public Task RefreshCamerasAsync()
    {
        // Refreshes run one after another; a request during one runs once more afterwards.
        _cameraRefresh = _cameraRefresh.ContinueWith(_ => RefreshCamerasCoreAsync(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext()).Unwrap();
        return _cameraRefresh;
    }

    private async Task RefreshCamerasCoreAsync()
    {
        IsRefreshingCameras = true;
        try
        {
            IReadOnlyList<CameraDevice> devices;
            try
            {
                devices = await Task.Run(_cameras.List).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                CameraMessage = $"Could not list cameras: {ex.Message}";
                return;
            }

            _cameraDevices = CameraDeviceCatalog.KeepKnownModes(devices, _cameraDevices);
            ApplyCameraList(FirstCameraWish());
            _camerasListed = true;
        }
        finally
        {
            IsRefreshingCameras = false;
        }
    }

    /// <summary>The camera to show: a command-line choice (first listing only), else the current one, else the saved one.</summary>
    private CameraSelection? FirstCameraWish()
    {
        if (_startupCameraSpec is { } spec)
        {
            _startupCameraSpec = null;
            var found = CameraDeviceCatalog.Find(_cameraDevices, spec);
            if (found.Device is { } device)
            {
                return CameraSelection.From(device);
            }

            Status = found.Error ?? $"No camera matches '{spec}'.";
            return CameraDeviceCatalog.TryParseIndex(spec, out var index)
                ? new CameraSelection(null, null, index)
                : new CameraSelection(null, spec, null);
        }

        return SelectedCamera?.Selection ?? (_camerasListed ? null : _preferences.Selection);
    }

    private void ApplyCameraList(CameraSelection? wish)
    {
        _updatingCameras = true;
        try
        {
            var choices = _cameraDevices.Select(d => CameraChoice.Connected(d, PickerBackend)).ToList();
            CameraChoice? selected;
            if (wish is null)
            {
                var fallback = CameraDeviceCatalog.DefaultChoice(_cameraDevices);
                selected = choices.FirstOrDefault(c => c.Device == fallback);
            }
            else if (CameraDeviceCatalog.Match(_cameraDevices, wish) is { } match)
            {
                selected = choices.First(c => c.Device == match);
            }
            else
            {
                // Remembered but missing: say so rather than silently using another camera.
                selected = CameraChoice.Missing(wish);
                choices.Add(selected);
            }

            Cameras.Clear();
            foreach (var c in choices)
            {
                Cameras.Add(c);
            }

            SelectedCamera = selected;
            if (selected is null)
            {
                CameraMessage = "No cameras found. Plug one in; the list refreshes by itself.";
            }
        }
        finally
        {
            _updatingCameras = false;
        }
    }

    /// <summary>The connected camera to open, or an exception that says why there isn't one.</summary>
    private CameraDevice RequireCamera() => SelectedCamera switch
    {
        { Device: { } device } => device,
        { } missing => throw new InvalidOperationException($"{missing.Title} is not connected. Plug it in or pick another camera."),
        null => throw new InvalidOperationException("No camera is selected (none found). Plug one in and press Refresh."),
    };

    public IReadOnlyList<double> PreviewRates { get; } = [1, 2, 3, 5];

    [ObservableProperty]
    public partial SourceKind Kind { get; set; } = SourceKind.Camera;

    /// <summary>The Simulator link channel (the Simulator app serves "default" unless told otherwise).</summary>
    [ObservableProperty]
    public partial string SimulatorChannel { get; set; } = "default";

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
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand))]
    public partial RunState State { get; private set; }

    /// <summary>True from Start until the device is released again (the source settings are locked meanwhile).</summary>
    public bool IsRunning => State != RunState.Stopped;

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
    [NotifyPropertyChangedFor(nameof(ExposureSeconds))]
    public partial double CameraExposure { get; set; } = -5;

    [ObservableProperty]
    public partial double CameraGain { get; set; }

    /// <summary>The exposure drop-down: each driver step with its time, longest first.</summary>
    public ObservableCollection<ExposureStep> ExposureSteps { get; } = [];

    /// <summary>The current exposure as a time, e.g. <c>≈ 1/30 s</c> (or "set by the camera" on auto).</summary>
    public string ExposureSeconds => CameraAutoExposure
        ? "set by the camera"
        : $"≈ {ExposureConversion.FormatSeconds(ExposureConversion.Seconds(CameraExposure, _exposureOffset))}";

    /// <summary>E.g. <c>Exposure: longer = brighter, fewer frames per second; max ≈ 0.47 s on this camera.</c></summary>
    [ObservableProperty]
    public partial string ExposureHelp { get; set; } = string.Empty;

    /// <summary>E.g. <c>Gain: 0–255. Higher = brighter but noisier; …</c></summary>
    [ObservableProperty]
    public partial string GainHelp { get; set; } = string.Empty;

    /// <summary>E.g. <c>0–255</c>, shown beside the gain box.</summary>
    [ObservableProperty]
    public partial string GainRange { get; set; } = string.Empty;

    partial void OnCameraAutoExposureChanged(bool value) => OnPropertyChanged(nameof(ExposureSeconds));

    /// <summary>Fills the exposure list and help texts from the running source's ranges.</summary>
    private void ShowCameraRanges(CameraCapabilities caps)
    {
        // The 4K fisheye (and the Simulator, which models it) has a measured offset; other cameras get DirectShow's nominal one.
        var measured = Kind == SourceKind.Simulator
            || ExposureConversion.OffsetFor(SelectedCamera?.Device?.UsbId) != 0;
        _exposureOffset = measured ? ExposureConversion.WebcamLog2Offset : 0;
        var range = caps.Exposure ?? new ValueRange(-13, 0, 1);
        var step = range.Step is > 0 ? range.Step.Value : 1;

        var steps = new List<ExposureStep>();
        for (var v = range.Max; v >= range.Min - 1e-9 && steps.Count < 64; v -= step)
        {
            var value = Math.Round(v, 3);
            steps.Add(new ExposureStep(
                value,
                string.Create(CultureInfo.InvariantCulture, $"{ExposureConversion.FormatSeconds(ExposureConversion.Seconds(value, _exposureOffset))}  (step {value:0.###})")));
        }

        // Clearing the list makes the drop-down push "no selection" back into CameraExposure, so only rebuild it
        // when it changes, then show the current value again.
        if (!steps.SequenceEqual(ExposureSteps))
        {
            ExposureSteps.Clear();
            foreach (var s in steps)
            {
                ExposureSteps.Add(s);
            }

            OnPropertyChanged(nameof(CameraExposure));
        }

        var max = ExposureConversion.FormatSeconds(ExposureConversion.Seconds(range.Max, _exposureOffset));
        ExposureHelp = measured
            ? $"Exposure: longer = brighter, fewer frames per second; max ≈ {max} on this camera. Times are measured; the number in brackets is the driver's own step."
            : $"Exposure: longer = brighter, fewer frames per second; max ≈ {max} (nominal: this camera's real times may differ). The number in brackets is the driver's own step.";
        OnPropertyChanged(nameof(ExposureSeconds));

        if (caps.Gain is { } g)
        {
            GainRange = string.Create(CultureInfo.InvariantCulture, $"{g.Min:0.###}–{g.Max:0.###}");
            GainHelp = $"Gain: {GainRange} on this camera. Higher = brighter but noisier; it doesn't slow the frame rate. Prefer a longer exposure first.";
        }
        else
        {
            GainRange = string.Empty;
            GainHelp = "Gain: higher = brighter but noisier; it doesn't slow the frame rate.";
        }
    }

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
        UpdateRecordingHeadline();
        if (value)
        {
            // A recording is usually left running for hours: show only the clock and status (Show picture brings it back).
            IsQuietView = true;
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
            CancelReconnect();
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
        // Not for a run that has been stopped (or cancelled while starting) since this was queued.
        if (_recorder is not null || !IsRecording || !ReferenceEquals(_source, source) || State != RunState.Running)
        {
            return Task.CompletedTask;
        }

        try
        {
            if (!TryBuildSchedule(out var schedule, out var scheduleError))
            {
                throw new InvalidOperationException(scheduleError);
            }

            var recorder = _recorders.Create(
                new RecorderOptions
                {
                    Root = RecordRoot.Trim().Trim('"'),
                    TargetFps = RecordFps,
                    MinFreeGb = RecordMinFreeGb,
                    Schedule = schedule,
                    Source = new SourceInfo(source.Name, SourceKindTag),
                    Software = SoftwareInfo.FromAssembly(typeof(MainViewModel).Assembly),
                });
            recorder.Message += (_, e) => _ui.Post(_ => Status = $"Recorder: {e.Message}", null);
            _recorder = recorder;
            RecordStatus = $"Recording to {recorder.Layout.GetFolder(ProductKind.Continuous)}";
            UpdateRecordingHeadline(recorder.Stats.State);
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

        try
        {
            await recorder.StopAsync().ConfigureAwait(true);
            RecordStatus = "Stopped. " + FormatRecorderStats(recorder.Stats);
            UpdateRecordingHeadline(recorder.Stats.State);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The writer could not finish the session's files (e.g. the drive went away). Say so; the source still stops.
            Trace.TraceError($"Recorder failed while stopping: {ex}");
            RecordStatus = $"Recorder stopped with an error: {ex.Message}";
        }
    }

    internal static string FormatRecorderStats(RecorderStats s) => string.Create(
        CultureInfo.InvariantCulture,
        $"{s.State}: {s.FramesWritten} frames, {s.BytesWritten / 1e6:0.0} MB, {s.AverageFrameBytes / 1e6:0.000} MB/frame, coverage {(s.Coverage is { } c ? $"{c:P0}" : "?")}, gaps {s.Gaps}, free {(s.FreeBytes is { } f ? $"{f / 1e9:0.0} GB" : "?")}, dropped {s.FramesDropped}{(s.WriteErrors > 0 ? $", write errors {s.WriteErrors}" : "")}");

    /// <summary>Starts a run. Ignored unless stopped (e.g. pressed again while the last run is still stopping).</summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    public Task StartAsync() => CanStart() ? _startPhase = StartRunAsync() : Task.CompletedTask;

    private bool CanStart() => State == RunState.Stopped && _disposeTask is null;

    /// <summary>
    /// The starting phase (UI thread). Ends with the run either Running or, if it failed or Stop / close cancelled
    /// it, with everything it opened released. Never throws.
    /// </summary>
    private async Task StartRunAsync()
    {
        using var startCts = new CancellationTokenSource();
        var ct = startCts.Token;
        _startCts = startCts;
        State = RunState.Starting;
        Status = "Starting…";
        IFrameSource? source = null;
        try
        {
            if (Kind == SourceKind.Camera && !_camerasListed)
            {
                await RefreshCamerasAsync().ConfigureAwait(true);
            }

            if (StartAbandoned(ct))
            {
                return; // Stop owns the state from here.
            }

            source = _factory.Create(BuildRequest());
            SourceName = source.Name;
            FramesReceived = 0;
            DroppedFrames = 0;
            MeasuredFps = 0;
            AppliedSettings = "-";
            LastFrameTime = "-";

            var opening = source;
            var start = Task.Run(() => opening.StartAsync(ct), CancellationToken.None);
            await start.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);

            if (StartAbandoned(ct))
            {
                if (start.Exception is { } late)
                {
                    Trace.TraceWarning($"{source.Name} failed to start after Stop was pressed: {late.GetBaseException().Message}");
                }

                // Stop is waiting for this: release the device before the state says Stopped.
                await ReleaseAsync(source).ConfigureAwait(true);
                source = null;
                return;
            }

            if (!start.IsCompletedSuccessfully)
            {
                await ReleaseAsync(source).ConfigureAwait(true);
                source = null;
                State = RunState.Stopped;
                Status = $"Could not start: {start.Exception?.GetBaseException().Message ?? "cancelled"}";
                return;
            }

            // Running. Hand the whole run over in one go on the UI thread, so a Stop sees all of it or none.
            SourceName = source.Name;
            _source = source;
            _startCts = null;
            _consumerCts = new CancellationTokenSource();
            var token = _consumerCts.Token;
            var running = source;
            _consumer = Task.Run(() => ConsumeAsync(running, token), CancellationToken.None);
            State = RunState.Running;
            Status = "Running";
            source = null; // owned by the run (and its stop) now

            if (IsRecording)
            {
                await ChainRecorderTransition(() => StartRecorderAsync(running)).ConfigureAwait(true);
            }

            if (ReferenceEquals(_source, running) && running is ICameraControl control && running.Capabilities.SupportsControl)
            {
                _control = control;
                ShowCameraRanges(running.Capabilities);
                CameraControlAvailable = true;
                await ReadBackCameraAsync().ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            // Our own errors before the source started (no camera selected, nothing to replay, …).
            if (source is not null)
            {
                await ReleaseAsync(source).ConfigureAwait(true);
            }

            if (!StartAbandoned(ct))
            {
                State = RunState.Stopped;
                Status = $"Could not start: {ex.Message}";
            }
        }
        finally
        {
            if (ReferenceEquals(_startCts, startCts))
            {
                _startCts = null;
            }
        }
    }

    /// <summary>True when Stop or close has taken over a start in progress.</summary>
    private bool StartAbandoned(CancellationToken ct) => ct.IsCancellationRequested || State != RunState.Starting;

    /// <summary>Stops and disposes a source that never became the run; failures are logged, not thrown.</summary>
    private static async Task ReleaseAsync(IFrameSource source)
    {
        try
        {
            await source.DisposeAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Error releasing {source.Name}: {ex}");
        }
    }

    private bool CanStop() => State is RunState.Starting or RunState.Running;

    /// <summary>Stops the run, or cancels a start in progress. The state reads Stopped once the device is released.</summary>
    [RelayCommand(CanExecute = nameof(CanStop))]
    public async Task StopAsync()
    {
        CancelReconnect();
        await StopCoreAsync().ConfigureAwait(true);
        Status = "Stopped";
    }

    /// <summary>Stops the source. Safe to call more than once: later calls share the first stop.</summary>
    public ValueTask DisposeAsync()
    {
        CancelReconnect();
        return new(_disposeTask ??= StopCoreAsync());
    }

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

    /// <summary>
    /// Stops the run (UI thread). The Stop button, a source that ends by itself and <see cref="DisposeAsync"/> can
    /// overlap; a stop already in progress is shared rather than started again.
    /// </summary>
    private Task StopCoreAsync() => _stopTask is { IsCompleted: false } running ? running : _stopTask = StopRunAsync();

    private async Task StopRunAsync()
    {
        if (State == RunState.Stopped)
        {
            return;
        }

        // Starting: cancel the start and wait for it to unwind. It releases whatever it opened (an uninterruptible
        // native open is released as soon as it returns), so this waits as long as the device stays open.
        var wasStarting = State == RunState.Starting;
        State = RunState.Stopping;
        Status = "Stopping…";
        if (wasStarting)
        {
            if (_startCts is { } startCts)
            {
                await startCts.CancelAsync().ConfigureAwait(true);
            }

            await _startPhase.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        }

        // Take the whole run at once, with no await in between, so nothing else (a second stop, the consumer's
        // "source ended" callback) can see half of it.
        var source = _source;
        var consumer = _consumer;
        var consumerCts = _consumerCts;
        _source = null;
        _consumer = null;
        _consumerCts = null;
        _control = null;
        CameraControlAvailable = false;

        try
        {
            // 1. Recorder first, while the source is still open: it stops taking frames, writes what is queued and
            //    closes the session (final CSV line, log and sidecar).
            await ChainRecorderTransition(StopRecorderAsync).ConfigureAwait(true);

            // 2. Source: stopping completes its Frames channel, so the consumer's loop ends normally.
            if (source is not null)
            {
                await source.StopAsync().ConfigureAwait(true);
            }

            // 3. Consumer: normally finished by now. Cancelled only if a source failed to complete its channel.
            if (consumer is not null)
            {
                using var timeout = new CancellationTokenSource();
                var finished = await Task.WhenAny(consumer, Task.Delay(ConsumerStopTimeout, _time, timeout.Token)).ConfigureAwait(true);
                await timeout.CancelAsync().ConfigureAwait(true);
                if (finished != consumer)
                {
                    Trace.TraceWarning($"Frame reader did not finish within {ConsumerStopTimeout.TotalSeconds:0} s of stopping the source; cancelling it.");
                    await consumerCts!.CancelAsync().ConfigureAwait(true);
                }

                await consumer.ConfigureAwait(true);
            }
        }
        finally
        {
            consumerCts?.Dispose();
            if (source is not null)
            {
                await source.DisposeAsync().ConfigureAwait(true);
            }

            State = RunState.Stopped;
        }
    }

    /// <summary>The source kind written to recordings: "flashcap" or "webcam" (OpenCV) for a camera, as before, else "replay" / "simulator".</summary>
    private string SourceKindTag => Kind switch
    {
        SourceKind.Camera => CaptureMethod == CaptureMethod.Standard ? "flashcap" : "webcam",
        _ => Kind.ToString().ToLowerInvariant(),
    };

    private SourceRequest BuildRequest()
    {
        if (Kind == SourceKind.Simulator)
        {
            return new SimulatorSourceRequest(string.IsNullOrWhiteSpace(SimulatorChannel) ? "default" : SimulatorChannel.Trim());
        }

        if (Kind == SourceKind.Camera)
        {
            var camera = RequireCamera();
            var mode = SelectedMode;
            if (CaptureMethod == CaptureMethod.Standard)
            {
                if (mode is null)
                {
                    throw new InvalidOperationException(
                        $"{camera.DisplayName} did not list any resolutions (another app may be using it). Close that app and press Refresh.");
                }

                // By device path (strict), so a re-plug that renumbers the cameras can't open the wrong one.
                return new FlashCapSourceRequest(
                    camera.Name,
                    camera.Index,
                    mode.Width,
                    mode.Height,
                    mode.FramesPerSecond,
                    DeviceId: camera.DevicePath,
                    FourCC: mode.FourCC);
            }

            var backend = CaptureMethodChoice.BackendOf(CaptureMethod);
            return new WebcamSourceRequest(
                camera.IndexFor(backend),
                backend,
                new CameraSettings { Width = mode?.Width, Height = mode?.Height, FourCC = mode?.FourCC },
                camera.DisplayName);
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
                    // No picture in the quiet view: decoding a 4K frame is the costliest step here.
                    if (!_quiet
                        && (lastPreview == 0 || _time.GetElapsedTime(lastPreview, now) >= previewInterval)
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
            // async void on the UI thread: a failure reaches the app's unhandled-exception handler instead of vanishing.
            _ui.Post(async _ => await OnSourceEndedAsync(source, endMessage).ConfigureAwait(true), null);
        }
    }

    private async Task OnSourceEndedAsync(IFrameSource source, string message)
    {
        if (_disposeTask is not null || !ReferenceEquals(_source, source))
        {
            return; // already being stopped (Stop or shutdown), which owns the status, or a later run has started.
        }

        await StopCoreAsync().ConfigureAwait(true);
        Status = message;
        ReconnectIfRecording(message);
    }

    private void ShowPreview(OpenCvSharp.Mat prepared)
    {
        try
        {
            if (!_quiet)
            {
                LiveImage = _preview.Render(prepared);
            }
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
        var recorderStats = recorder?.Stats;
        var recorderText = recorderStats is null ? null : FormatRecorderStats(recorderStats);
        _ui.Post(
            _ =>
            {
                FramesReceived = frames;
                MeasuredFps = double.IsFinite(fps) ? Math.Round(fps, 2) : 0;
                DroppedFrames = dropped;
                AppliedSettings = settings;
                LastFrameTime = stamp;
                // Only while that recorder is still the current one (a stop may have overtaken this update).
                if (recorder is not null && ReferenceEquals(recorder, _recorder))
                {
                    RecordStatus = recorderText!;
                    UpdateRecordingHeadline(recorderStats!.State);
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

        // --Device 1 or --Device "HD USB CAMERA" (a name or part of one) picks the camera for this run; it is
        // looked up when the camera list is first read, and not remembered unless chosen again in the drop-down.
        if (!string.IsNullOrWhiteSpace(options.Device))
        {
            _startupCameraSpec = options.Device.Trim();
            if (string.IsNullOrWhiteSpace(options.Replay))
            {
                Kind = SourceKind.Camera;
            }
        }

        if (!string.IsNullOrWhiteSpace(options.Channel))
        {
            SimulatorChannel = options.Channel;
        }

        // --Source Camera|Replay|Simulator, the older Webcam / FlashCap, --CaptureMethod and --Backend: this run only.
        var startup = StartupSource.From(options.Source, options.CaptureMethod, options.Backend);
        if (startup.Kind is { } kind)
        {
            Kind = kind;
        }

        if (startup.Method is { } method)
        {
            WithoutSaving(() => CaptureMethod = method);
        }

        if (startup.Error is { } error)
        {
            Status = error;
        }

        // --Width / --Height: the nearest mode the camera offers, picked when its modes are first listed.
        if (options.Width is > 0 || options.Height is > 0)
        {
            _startupSize = (options.Width is > 0 ? options.Width : null, options.Height is > 0 ? options.Height : null);
        }

        if (!string.IsNullOrWhiteSpace(options.FlashCapDevice))
        {
            // Older spelling of --Device; kept so existing shortcuts still work.
            _startupCameraSpec ??= options.FlashCapDevice.Trim();
        }

        // Recording options on the command line are for this run; the saved settings stay as they were.
        WithoutSavingLive(() =>
        {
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

            if (options.Schedule is { } onSchedule)
            {
                RecordOnSchedule = onSchedule;
            }

            if (options.Latitude is { } latitude)
            {
                SiteLatitude = latitude;
            }

            if (options.Longitude is { } longitude)
            {
                SiteLongitude = longitude;
            }

            if (options.SunAltitude is { } sunAltitude)
            {
                SunAltitude = sunAltitude;
            }
        });

        if (options.Record)
        {
            IsRecording = true;
        }

        // --Quiet true: open in the quiet view; --Quiet false: show the picture even when recording from the start.
        if (options.Quiet is { } quiet)
        {
            IsQuietView = quiet;
        }
    }
}
