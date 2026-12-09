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
    private const double ZoomStep = 1.5;

    private readonly FramePreviewRenderer _renderer = new();
    private readonly SemaphoreSlim _recorderGate = new(1, 1);
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private CancellationTokenSource? _runCts;
    private Task _run = Task.CompletedTask;
    private volatile IFrameRecorder? _recorder;
    private ICameraControl? _control;
    private string? _sourceName;
    private string? _recordRoot;
    private double _minFreeGb = 10;
    // The preview slot: 1 while a frame is being drawn or waits to be shown. Its holder alone may use or replace _last.
    private int _previewPending;
    private int _viewDirty;
    private Frame? _last;
    private volatile ViewTransform _view = ViewTransform.Fit;
    private int _viewPixelWidth;
    private int _viewPixelHeight;
    private double _pixelsPerUnit = 1;
    private double _rotationDegrees;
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
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsStopped), nameof(IsBusy), nameof(IdleText), nameof(CrosshairVisible), nameof(CanZoom), nameof(Overlay))]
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

            await ReleaseLastAsync().ConfigureAwait(true);
            Image = null;
            Fps = 0;
            ImageWidth = 0;
            ImageHeight = 0;
            OnPropertyChanged(nameof(CrosshairVisible));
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
                        // Holding the preview slot, so no render is using the last frame: replace it. An encoded
                        // frame's clone shares its bytes and decodes on its own, so this copies no pixels.
                        lastPreview = now;
                        var previous = _last;
                        _last = frame.Clone();
                        previous?.Dispose();
                        RenderLast();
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

    /// <summary>
    /// Worker thread, holding the preview slot: draws the visible part of the last frame at the view's pixel size
    /// and posts it to the screen, which frees the slot.
    /// </summary>
    private void RenderLast()
    {
        OpenCvSharp.Mat prepared;
        int width, height;
        try
        {
            var image = _last!.Image;
            width = image.Width;
            height = image.Height;
            var vw = Volatile.Read(ref _viewPixelWidth);
            var vh = Volatile.Read(ref _viewPixelHeight);
            prepared = ViewRenderer.Render(image, _view, vw > 0 ? vw : 1280, vh > 0 ? vh : 720, Volatile.Read(ref _rotationDegrees));
        }
        catch (Exception ex) when (ex is InvalidDataException or ObjectDisposedException or OpenCvSharp.OpenCVException)
        {
            // A damaged JPEG (the recorder kept its bytes anyway): skip it.
            Volatile.Write(ref _previewPending, 0);
            return;
        }

        _ui.Post(_ => ShowPreview(prepared, width, height), null);
    }

    /// <summary>Draws the last frame again for a new zoom, pan or view size (UI thread), without waiting for the next frame.</summary>
    private void RequestRender()
    {
        if (_last is null)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _previewPending, 1, 0) == 0)
        {
            if (_last is null)
            {
                Volatile.Write(ref _previewPending, 0);
                return;
            }

            _ = Task.Run(RenderLast);
        }
        else
        {
            Volatile.Write(ref _viewDirty, 1); // drawn again as soon as the render in progress is shown
        }
    }

    private void ShowPreview(OpenCvSharp.Mat prepared, int imageWidth, int imageHeight)
    {
        try
        {
            if (State == PaneState.Running)
            {
                if (imageWidth != ImageWidth || imageHeight != ImageHeight)
                {
                    ImageWidth = imageWidth;
                    ImageHeight = imageHeight;
                    SetView(_view);
                }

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

        if (Interlocked.Exchange(ref _viewDirty, 0) == 1 && State == PaneState.Running)
        {
            RequestRender();
        }
    }

    /// <summary>Waits (UI thread) until no render is using the last frame, then releases it.</summary>
    private async Task ReleaseLastAsync()
    {
        for (var i = 0; i < 200 && Interlocked.CompareExchange(ref _previewPending, 1, 0) != 0; i++)
        {
            await Task.Delay(10).ConfigureAwait(true);
        }

        _last?.Dispose();
        _last = null;
        Volatile.Write(ref _viewDirty, 0);
        Volatile.Write(ref _previewPending, 0);
    }

    // ---- Zoom, pan and crosshair (UI thread) ----

    /// <summary>The picture's size in camera pixels, once a frame has been shown; 0 before.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanZoom), nameof(CrosshairVisible))]
    public partial int ImageWidth { get; private set; }

    [ObservableProperty]
    public partial int ImageHeight { get; private set; }

    /// <summary>E.g. <c>Fit (50%)</c> or <c>200%</c>: screen pixels per camera pixel.</summary>
    [ObservableProperty]
    public partial string ZoomText { get; private set; } = "Fit";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CrosshairVisible))]
    public partial bool ShowCrosshair { get; set; }

    public bool CrosshairVisible => ShowCrosshair && IsRunning && ImageWidth > 0;

    /// <summary>The middle of the camera's picture, in the view's units (it moves with zoom and pan).</summary>
    [ObservableProperty]
    public partial double CrosshairX { get; private set; }

    [ObservableProperty]
    public partial double CrosshairY { get; private set; }

    /// <summary>The picture area's size in device-independent units (for the mouse and the crosshair).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanZoom))]
    public partial double ViewWidth { get; private set; }

    [ObservableProperty]
    public partial double ViewHeight { get; private set; }

    public bool CanZoom => IsRunning && ImageWidth > 0 && ViewWidth > 0;

    /// <summary>The picture area changed size: <paramref name="width"/> × <paramref name="height"/> units, <paramref name="pixelsPerUnit"/> screen pixels per unit.</summary>
    public void SetViewSize(double width, double height, double pixelsPerUnit)
    {
        ViewWidth = width;
        ViewHeight = height;
        Volatile.Write(ref _viewPixelWidth, Math.Max(1, (int)Math.Round(width * pixelsPerUnit)));
        Volatile.Write(ref _viewPixelHeight, Math.Max(1, (int)Math.Round(height * pixelsPerUnit)));
        _pixelsPerUnit = pixelsPerUnit > 0 ? pixelsPerUnit : 1;
        SetView(_view);
    }

    /// <summary>Mouse wheel: zoom by <paramref name="factor"/> keeping the point under the mouse still.</summary>
    public void ZoomAt(double factor, double x, double y)
    {
        if (CanZoom)
        {
            SetView(_view.ZoomAt(factor, x, y, BoxWidth, BoxHeight, ViewWidth, ViewHeight));
        }
    }

    /// <summary>Mouse drag: move the picture by (dx, dy) units.</summary>
    public void PanBy(double dx, double dy)
    {
        if (CanZoom)
        {
            SetView(_view.PanBy(dx, dy, BoxWidth, BoxHeight, ViewWidth, ViewHeight));
        }
    }

    [RelayCommand]
    private void ZoomIn()
    {
        if (CanZoom)
        {
            SetView(_view.ZoomBy(ZoomStep, BoxWidth, BoxHeight, ViewWidth, ViewHeight));
        }
    }

    [RelayCommand]
    private void ZoomOut()
    {
        if (CanZoom)
        {
            SetView(_view.ZoomBy(1 / ZoomStep, BoxWidth, BoxHeight, ViewWidth, ViewHeight));
        }
    }

    /// <summary>The whole picture, centred.</summary>
    [RelayCommand]
    private void FitView() => SetView(ViewTransform.Fit);

    /// <summary>Back to the middle of the picture, keeping the zoom.</summary>
    [RelayCommand]
    private void Recentre() => SetView(_view.Recentre());

    /// <summary>One camera pixel per screen pixel.</summary>
    [RelayCommand]
    private void ActualPixels()
    {
        if (CanZoom)
        {
            SetView(_view.ActualPixels(BoxWidth, BoxHeight, Volatile.Read(ref _viewPixelWidth), Volatile.Read(ref _viewPixelHeight)));
        }
    }

    // ---- Rotation (display only: the recording keeps the camera's own picture) ----

    /// <summary>How far the picture is turned on screen, degrees clockwise, in (−180, 180].</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RotationText), nameof(IsRotated))]
    public partial double Rotation { get; set; }

    /// <summary>E.g. <c>90°</c>; empty when not turned.</summary>
    public string RotationText => ImageRotation.Describe(Rotation);

    public bool IsRotated => ImageRotation.Normalize(Rotation) != 0;

    /// <summary>The upright box holding the turned picture: what zoom and pan work on.</summary>
    private double BoxWidth => ImageRotation.RotatedSize(ImageWidth, ImageHeight, Rotation).Width;

    private double BoxHeight => ImageRotation.RotatedSize(ImageWidth, ImageHeight, Rotation).Height;

    partial void OnRotationChanged(double oldValue, double newValue)
    {
        Volatile.Write(ref _rotationDegrees, ImageRotation.Normalize(newValue));
        var view = _view;
        if (ImageWidth > 0 && !view.IsFit)
        {
            // Keep the part of the sky in the middle of the view in the middle while it turns.
            var (oldW, oldH) = ImageRotation.RotatedSize(ImageWidth, ImageHeight, oldValue);
            var (x, y) = ImageRotation.FromRotated(view.CenterX * oldW, view.CenterY * oldH, ImageWidth, ImageHeight, oldValue);
            var (newW, newH) = ImageRotation.RotatedSize(ImageWidth, ImageHeight, newValue);
            var (nx, ny) = ImageRotation.ToRotated(x, y, ImageWidth, ImageHeight, newValue);
            view = view with { CenterX = nx / newW, CenterY = ny / newH };
        }

        SetView(view);
        RequestRender();
    }

    /// <summary>A quarter turn anticlockwise.</summary>
    [RelayCommand]
    private void RotateLeft() => Rotation = ImageRotation.Normalize(Math.Round(Rotation) - 90);

    /// <summary>A quarter turn clockwise.</summary>
    [RelayCommand]
    private void RotateRight() => Rotation = ImageRotation.Normalize(Math.Round(Rotation) + 90);

    [RelayCommand]
    private void ResetRotation() => Rotation = 0;

    /// <summary>
    /// Whether this camera's picture turns red in night vision (the default). Off, it keeps its colours, still dimmed
    /// by the theme's image brightness. Display only, like everything else here.
    /// </summary>
    [ObservableProperty]
    public partial bool NightVisionTint { get; set; } = true;

    partial void OnNightVisionTintChanged(bool value) => _renderer.Tinted = value;

    /// <summary>The rotation, zoom, pan and tint, to remember.</summary>
    public CameraDisplay Display => new(ImageRotation.Normalize(Rotation), _view.Zoom, _view.CenterX, _view.CenterY, NightVisionTint);

    /// <summary>Puts back a remembered display (zoom and pan are checked against the picture once it arrives).</summary>
    public void RestoreDisplay(CameraDisplay display)
    {
        _view = display.View;
        Rotation = display.Rotation;
        NightVisionTint = display.NightVisionTint;
    }

    private void SetView(ViewTransform view)
    {
        if (ImageWidth > 0 && ViewWidth > 0)
        {
            view = view.Clamp(BoxWidth, BoxHeight, ViewWidth, ViewHeight);
            var g = view.Layout(BoxWidth, BoxHeight, ViewWidth, ViewHeight);
            (CrosshairX, CrosshairY) = g.ImageToView(BoxWidth / 2, BoxHeight / 2);
            var percent = g.Scale * _pixelsPerUnit * 100;
            ZoomText = view.IsFit
                ? string.Create(CultureInfo.InvariantCulture, $"Fit ({percent:0}%)")
                : string.Create(CultureInfo.InvariantCulture, $"{percent:0}%");
        }

        OnPropertyChanged(nameof(CrosshairVisible));
        if (view == _view)
        {
            return;
        }

        _view = view;
        RequestRender();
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
