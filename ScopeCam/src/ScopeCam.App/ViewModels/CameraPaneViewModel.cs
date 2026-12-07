using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScopeCam.Core;
using SkyCam.Capture.FlashCap;
using SkyCam.Core;
using SkyCam.Core.Devices;
using SkyCam.Core.Recording;
using SkyCam.Core.Storage;
using SkyCam.Presentation;

namespace ScopeCam.App.ViewModels;

/// <summary>Where a camera is. Only <see cref="Stopped"/> means the camera is released.</summary>
public enum PaneState
{
    Stopped,
    Starting,
    Running,
    Stopping,
}

/// <summary>
/// One of the two cameras: its picker, resolution, start/stop, picture, exposure and gain, and its recorder.
/// </summary>
/// <remarks>
/// A run is one task (<see cref="RunAsync"/>) from opening the camera to releasing it; Stop cancels it and waits.
/// Frames are read on a worker thread: each is offered to the recorder (which keeps the camera's own JPEG bytes,
/// no re-encoding) and, when the screen is ready for one, decoded and shown.
/// </remarks>
public sealed partial class CameraPaneViewModel : ObservableObject, IAsyncDisposable
{
    private static readonly TimeSpan MinPreviewInterval = TimeSpan.FromSeconds(1.0 / 30);
    private static readonly TimeSpan StatsInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan FpsWindow = TimeSpan.FromSeconds(2);

    private readonly SynchronizationContext _ui;
    private readonly FramePreviewRenderer _renderer = new() { MaxWidth = 1920 };
    private readonly SemaphoreSlim _recorderGate = new(1, 1);
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private CancellationTokenSource? _runCts;
    private Task _run = Task.CompletedTask;
    private volatile IFrameRecorder? _recorder;
    private ICameraControl? _control;
    private string? _sourceName;
    private string? _recordRoot;
    private double _minFreeGb = 10;
    private int _previewPending;
    private bool _showingSettings;
    private bool _settingsDirty;

    public CameraPaneViewModel(ScopeCamera camera, SynchronizationContext ui)
    {
        Camera = camera;
        _ui = ui;
        Title = ScopeCameras.DisplayName(camera);
    }

    /// <summary>Raised when the user picks a camera (not when the list is refreshed).</summary>
    public event EventHandler? CameraPicked;

    /// <summary>Raised when the user picks a resolution.</summary>
    public event EventHandler? ModePicked;

    public ScopeCamera Camera { get; }

    /// <summary>"Finder" or "Eyepiece".</summary>
    public string Title { get; }

    public ObservableCollection<CameraDevice> Cameras { get; } = [];

    public ObservableCollection<CameraModeChoice> Modes { get; } = [];

    public ObservableCollection<ExposureStep> ExposureStepList { get; } = [];

    [ObservableProperty]
    public partial CameraDevice? SelectedCamera { get; set; }

    [ObservableProperty]
    public partial CameraModeChoice? SelectedMode { get; set; }

    /// <summary>A warning under the camera picker (e.g. the remembered camera isn't connected); empty when none.</summary>
    [ObservableProperty]
    public partial string CameraMessage { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsStopped), nameof(IsBusy), nameof(IdleText))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand))]
    public partial PaneState State { get; private set; }

    public bool IsRunning => State == PaneState.Running;

    public bool IsStopped => State == PaneState.Stopped;

    /// <summary>Opening or closing: the picture area says so.</summary>
    public bool IsBusy => State is PaneState.Starting or PaneState.Stopping;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IdleText))]
    public partial string Status { get; private set; } = "Stopped";

    /// <summary>What the picture area shows while there is no picture.</summary>
    public string IdleText => State switch
    {
        PaneState.Starting => $"{Title}: starting…",
        PaneState.Stopping => $"{Title}: stopping…",
        PaneState.Running => string.Empty,
        _ => Status is "Stopped" or "" ? $"{Title} camera is off." : $"{Title} camera is off. {Status}",
    };

    [ObservableProperty]
    public partial ImageSource? Image { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Overlay))]
    public partial double Fps { get; private set; }

    [ObservableProperty]
    public partial long Frames { get; private set; }

    [ObservableProperty]
    public partial long Dropped { get; private set; }

    /// <summary>E.g. <c>1920 × 1080 · 30.0 fps</c>, shown over the picture.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Overlay))]
    public partial string ModeText { get; private set; } = string.Empty;

    public string Overlay => IsRunning
        ? string.Create(CultureInfo.InvariantCulture, $"{Title}  ·  {ModeText}  ·  {Fps:0.0} fps")
        : Title;

    // ---- Camera settings ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExposureEnabled))]
    public partial bool ControlAvailable { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExposureEnabled))]
    public partial bool AutoExposure { get; set; }

    public bool ExposureEnabled => ControlAvailable && !AutoExposure;

    [ObservableProperty]
    public partial double Exposure { get; set; }

    [ObservableProperty]
    public partial double Gain { get; set; }

    [ObservableProperty]
    public partial double GainMin { get; private set; }

    [ObservableProperty]
    public partial double GainMax { get; private set; } = 100;

    [ObservableProperty]
    public partial bool GainAvailable { get; private set; }

    // ---- Recording ----

    /// <summary>Whether this camera records when Record is on (the per-camera tick box).</summary>
    [ObservableProperty]
    public partial bool RecordThis { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Overlay))]
    public partial bool IsRecording { get; private set; }

    [ObservableProperty]
    public partial string RecordStatus { get; private set; } = string.Empty;

    /// <summary>The camera's USB id, for the exposure law.</summary>
    private string? UsbId => SelectedCamera?.UsbId;

    partial void OnSelectedCameraChanged(CameraDevice? oldValue, CameraDevice? newValue)
    {
        if (_updatingList)
        {
            return;
        }

        CameraMessage = string.Empty;
        CameraPicked?.Invoke(this, EventArgs.Empty);
    }

    partial void OnSelectedModeChanged(CameraModeChoice? value)
    {
        if (!_updatingList && value is not null)
        {
            ModePicked?.Invoke(this, EventArgs.Empty);
        }
    }

    partial void OnAutoExposureChanged(bool value) => QueueApply();

    partial void OnExposureChanged(double value) => QueueApply();

    partial void OnGainChanged(double value) => QueueApply();

    partial void OnRecordThisChanged(bool value) => _ = UpdateRecorderAsync();

    private bool _updatingList;

    /// <summary>
    /// Replaces the camera list and selects <paramref name="selected"/> (null: none) and its mode, without raising
    /// <see cref="CameraPicked"/>. <paramref name="message"/> is shown under the picker.
    /// </summary>
    public void SetCameras(IReadOnlyList<CameraDevice> devices, CameraDevice? selected, CameraMode? rememberedMode, string message)
    {
        _updatingList = true;
        try
        {
            var current = SelectedCamera;
            Cameras.Clear();
            foreach (var d in devices)
            {
                Cameras.Add(d);
            }

            SelectedCamera = selected;
            CameraMessage = message;

            // A running camera keeps the mode it opened with; the list follows the camera otherwise.
            if (!IsStopped && current is not null && selected is not null && current.Id == selected.Id && Modes.Count > 0)
            {
                return;
            }

            ShowModes(selected, rememberedMode);
        }
        finally
        {
            _updatingList = false;
        }
    }

    /// <summary>Fills the resolution list for the selected camera and picks the remembered mode or the default.</summary>
    public void ShowModes(CameraDevice? device, CameraMode? rememberedMode)
    {
        var was = _updatingList;
        _updatingList = true;
        try
        {
            Modes.Clear();
            if (device is null)
            {
                SelectedMode = null;
                return;
            }

            var choices = CameraModeList.Build(device.Modes);
            foreach (var c in choices)
            {
                Modes.Add(c);
            }

            SelectedMode = CameraModeList.Find(choices, rememberedMode) ?? CameraModeList.Default(choices);
        }
        finally
        {
            _updatingList = was;
        }
    }

    private bool CanStart() => State == PaneState.Stopped;

    private bool CanStop() => State is PaneState.Starting or PaneState.Running;

    /// <summary>Opens the selected camera. Ignored unless stopped.</summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    public void Start()
    {
        if (State != PaneState.Stopped)
        {
            return;
        }

        if (SelectedCamera is not { } camera)
        {
            Status = Cameras.Count == 0 ? "No camera is connected." : $"Choose the {Title.ToLowerInvariant()} camera first.";
            return;
        }

        if (SelectedMode is not { } mode)
        {
            Status = $"{camera.DisplayName} did not list any resolutions (another program may be using it). Close that program and press ⟳.";
            return;
        }

        var cts = new CancellationTokenSource();
        _runCts = cts;
        State = PaneState.Starting;
        Status = $"Opening {camera.DisplayName}…";
        _run = RunAsync(camera, mode, cts);
    }

    /// <summary>Stops the camera (or a start in progress) and waits until it is released.</summary>
    [RelayCommand(CanExecute = nameof(CanStop))]
    public async Task StopAsync()
    {
        if (_runCts is { } cts)
        {
            await cts.CancelAsync().ConfigureAwait(true);
        }

        await _run.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(true);
        _recorderGate.Dispose();
        _applyGate.Dispose();
    }

    /// <summary>Turns recording on (into <paramref name="root"/>) or off (null) for this camera, if it is ticked and running.</summary>
    public Task SetRecordingAsync(string? root, double minFreeGb)
    {
        _recordRoot = root;
        _minFreeGb = minFreeGb;
        return UpdateRecorderAsync();
    }

    /// <summary>Refreshes the recording line from the recorder's counters (UI thread).</summary>
    public void RefreshRecordStatus()
    {
        if (_recorder is { } recorder)
        {
            var s = recorder.Stats;
            RecordStatus = s.State switch
            {
                RecorderState.DiskFull => "Stopped: the drive is nearly full.",
                RecorderState.Faulted => $"Stopped after write errors: {s.LastMessage}",
                _ => string.Create(CultureInfo.InvariantCulture, $"● {s.FramesWritten} frames, {s.BytesWritten / 1e6:0.0} MB{(s.FramesDropped > 0 ? $", {s.FramesDropped} dropped" : string.Empty)}"),
            };
        }
    }

    private async Task RunAsync(CameraDevice camera, CameraModeChoice mode, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        var source = new FlashCapWebcamSource(
            new FlashCapOptions
            {
                // By device path (strict), so a re-plug that renumbers the cameras can't open the wrong one.
                DeviceId = camera.DevicePath,
                DeviceIndex = camera.Index,
                DeviceName = camera.Name,
                Width = mode.Width,
                Height = mode.Height,
                FramesPerSecond = mode.FramesPerSecond,
                FourCC = mode.FourCC,
            },
            TimeProvider.System);
        string? endMessage = null;
        try
        {
            await Task.Run(() => source.StartAsync(ct), CancellationToken.None).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();

            _sourceName = source.Name;
            Frames = 0;
            Dropped = 0;
            Fps = 0;
            ModeText = mode.Label;
            State = PaneState.Running;
            Status = $"Running: {camera.DisplayName}";

            if (source.Capabilities.SupportsControl)
            {
                _control = source;
                ShowRanges(source.Capabilities, camera.UsbId);
                ControlAvailable = true;
                await ReadBackAsync().ConfigureAwait(true);
            }

            await UpdateRecorderAsync().ConfigureAwait(true);
            endMessage = await Task.Run(() => ConsumeAsync(source, ct), CancellationToken.None).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Trace.TraceError($"{Title} camera failed: {ex}");
            endMessage = State == PaneState.Starting
                ? $"Could not start: {ex.GetBaseException().Message}"
                : $"Camera error: {ex.GetBaseException().Message}";
        }
        finally
        {
            State = PaneState.Stopping;
            ControlAvailable = false;
            GainAvailable = false;
            _control = null;

            // Recorder first: it writes what is queued and closes the session's files.
            await StopRecorderAsync().ConfigureAwait(true);
            try
            {
                await source.DisposeAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Trace.TraceError($"Error releasing the {Title} camera: {ex}");
            }

            while (source.Frames.TryRead(out var left))
            {
                left.Dispose();
            }

            Image = null;
            Fps = 0;
            if (ReferenceEquals(_runCts, cts))
            {
                _runCts = null;
            }

            cts.Dispose();
            Status = endMessage ?? "Stopped";
            State = PaneState.Stopped;
        }
    }

    /// <summary>
    /// Worker thread: offers every frame to the recorder and shows as many as the screen keeps up with. Returns a
    /// message when the camera ends by itself (unplugged), or null when stopped.
    /// </summary>
    private async Task<string?> ConsumeAsync(FlashCapWebcamSource source, CancellationToken ct)
    {
        var time = TimeProvider.System;
        var arrivals = new Queue<long>();
        long frames = 0;
        long lastPreview = 0;
        long lastStats = 0;
        try
        {
            await foreach (var frame in source.Frames.ReadAllAsync(ct).ConfigureAwait(false))
            {
                using (frame)
                {
                    frames++;
                    _recorder?.Offer(frame);

                    var now = time.GetTimestamp();
                    arrivals.Enqueue(now);
                    while (arrivals.Count > 1 && time.GetElapsedTime(arrivals.Peek(), now) > FpsWindow)
                    {
                        arrivals.Dequeue();
                    }

                    if ((lastPreview == 0 || time.GetElapsedTime(lastPreview, now) >= MinPreviewInterval)
                        && Interlocked.CompareExchange(ref _previewPending, 1, 0) == 0)
                    {
                        lastPreview = now;
                        OpenCvSharp.Mat prepared;
                        try
                        {
                            prepared = _renderer.Prepare(frame.Image);
                        }
                        catch (InvalidDataException)
                        {
                            Volatile.Write(ref _previewPending, 0); // a damaged JPEG: skip it, the recorder kept its bytes
                            continue;
                        }

                        _ui.Post(_ => ShowPreview(prepared), null);
                    }

                    if (lastStats == 0 || time.GetElapsedTime(lastStats, now) >= StatsInterval)
                    {
                        lastStats = now;
                        var fps = arrivals.Count > 1
                            ? (arrivals.Count - 1) / time.GetElapsedTime(arrivals.Peek(), now).TotalSeconds
                            : 0;
                        var count = frames;
                        var dropped = source.DroppedFrames;
                        _ui.Post(_ => ShowStats(fps, count, dropped), null);
                    }
                }
            }

            return ct.IsCancellationRequested ? null : "The camera stopped sending pictures.";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            return $"Camera lost: {ex.GetBaseException().Message}";
        }
    }

    private void ShowPreview(OpenCvSharp.Mat prepared)
    {
        try
        {
            if (State == PaneState.Running)
            {
                Image = _renderer.Render(prepared);
            }
        }
        catch (Exception ex)
        {
            Status = $"Display error: {ex.Message}";
        }
        finally
        {
            prepared.Dispose();
            Volatile.Write(ref _previewPending, 0);
        }
    }

    private void ShowStats(double fps, long frames, long dropped)
    {
        if (State != PaneState.Running)
        {
            return;
        }

        Fps = fps;
        Frames = frames;
        Dropped = dropped;
    }

    // ---- Recording ----

    /// <summary>Starts or stops this camera's recorder to match Record, the tick box and whether the camera runs.</summary>
    private async Task UpdateRecorderAsync()
    {
        var want = _recordRoot is not null && RecordThis && State == PaneState.Running;
        if (want == (_recorder is not null))
        {
            return;
        }

        if (want)
        {
            await _recorderGate.WaitAsync().ConfigureAwait(true);
            try
            {
                if (_recorder is not null || _recordRoot is not { } root || !RecordThis || State != PaneState.Running)
                {
                    return;
                }

                var recorder = new ContinuousRecorder(
                    ScopeRecording.Options(root, Camera, _sourceName ?? Title, UsbId, _minFreeGb, SoftwareInfo.FromAssembly(typeof(CameraPaneViewModel).Assembly)),
                    TimeProvider.System);
                recorder.Message += (_, e) => Trace.TraceInformation($"{Title} recorder: {e.Message}");
                _recorder = recorder;
                IsRecording = true;
                RecordStatus = $"Recording to {recorder.Layout.GetFolder(ProductKind.Continuous)}";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                RecordStatus = $"Could not record: {ex.Message}";
            }
            finally
            {
                _recorderGate.Release();
            }
        }
        else
        {
            await StopRecorderAsync().ConfigureAwait(true);
        }
    }

    private async Task StopRecorderAsync()
    {
        await _recorderGate.WaitAsync().ConfigureAwait(true);
        try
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
                var s = recorder.Stats;
                RecordStatus = string.Create(CultureInfo.InvariantCulture, $"Saved {s.FramesWritten} frames ({s.BytesWritten / 1e6:0.0} MB) in {recorder.Layout.Root}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.TraceError($"{Title} recorder failed while stopping: {ex}");
                RecordStatus = $"Recording stopped with an error: {ex.Message}";
            }
            finally
            {
                IsRecording = false;
            }
        }
        finally
        {
            _recorderGate.Release();
        }
    }

    // ---- Camera settings ----

    private void ShowRanges(CameraCapabilities caps, string? usbId)
    {
        _showingSettings = true;
        try
        {
            var steps = ExposureSteps.Build(caps.Exposure, usbId);
            if (!steps.SequenceEqual(ExposureStepList))
            {
                ExposureStepList.Clear();
                foreach (var s in steps)
                {
                    ExposureStepList.Add(s);
                }

                OnPropertyChanged(nameof(Exposure));
            }

            if (caps.Gain is { } g && g.Max > g.Min)
            {
                GainMin = g.Min;
                GainMax = g.Max;
                GainAvailable = true;
            }
            else
            {
                GainAvailable = false;
            }
        }
        finally
        {
            _showingSettings = false;
        }
    }

    /// <summary>Shows what the camera is using now.</summary>
    [RelayCommand]
    public async Task ReadBackAsync()
    {
        if (_control is not { } control)
        {
            return;
        }

        try
        {
            Show(await control.ReadBackAsync().ConfigureAwait(true));
        }
        catch (Exception ex)
        {
            Status = $"Could not read the camera's settings: {ex.Message}";
        }
    }

    private void Show(CameraSettings settings)
    {
        _showingSettings = true;
        try
        {
            AutoExposure = settings.AutoExposure ?? AutoExposure;
            Exposure = settings.Exposure ?? Exposure;
            Gain = settings.Gain ?? Gain;
        }
        finally
        {
            _showingSettings = false;
        }
    }

    /// <summary>
    /// Sends exposure and gain to the camera as they change (a gain slider sends many values: the latest wins, and
    /// only one command is in flight at a time).
    /// </summary>
    private void QueueApply()
    {
        if (_showingSettings || _control is null)
        {
            return;
        }

        _settingsDirty = true;
        _ = ApplyLoopAsync();
    }

    private async Task ApplyLoopAsync()
    {
        if (!await _applyGate.WaitAsync(0).ConfigureAwait(true))
        {
            return; // the loop that is running will pick the change up
        }

        try
        {
            while (_settingsDirty && _control is { } control)
            {
                _settingsDirty = false;
                var requested = new CameraSettings
                {
                    AutoExposure = AutoExposure,
                    Exposure = AutoExposure ? null : Exposure,
                    Gain = GainAvailable ? Math.Round(Gain) : null,
                };
                try
                {
                    await control.ApplyAsync(requested).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    Status = $"The camera refused the setting: {ex.Message}";
                }
            }
        }
        finally
        {
            _applyGate.Release();
        }
    }
}
