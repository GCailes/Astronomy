using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using OpenCvSharp;
using SkyCam.App.Services;
using SkyCam.App.ViewModels;
using SkyCam.Core;
using SkyCam.Core.Devices;
using SkyCam.Core.Recording;
using SkyCam.Core.Sources;
using SkyCam.Presentation;

namespace SkyCam.App.Tests;

/// <summary>The Camera source: the Resolution list, remembered choices, the capture method and the command line.</summary>
public sealed class CameraPanelTests
{
    private const string LaptopPath = @"\\?\usb#vid_13d3&pid_5497&mi_00#6&8eee0cc&0&0000#{65e8773d-8f56-11d0-a3b9-00a0c9223196}\global";
    private const string FisheyePath = @"\\?\usb#vid_32e4&pid_0317&mi_00#6&37ae7eb1&0&0000#{65e8773d-8f56-11d0-a3b9-00a0c9223196}\global";
    private const string FisheyeKey = "usb#vid_32e4&pid_0317&mi_00#6&37ae7eb1&0&0000";

    private static readonly CameraMode[] FisheyeModes =
    [
        new(3840, 2160, "MJPG", 30), new(3840, 2160, "MJPG", 1), new(1920, 1080, "MJPG", 30), new(1280, 720, "MJPG", 30),
        new(640, 480, "MJPG", 30), new(3840, 2160, "YUY2", 1), new(1280, 720, "YUY2", 10), new(640, 480, "YUY2", 30),
    ];

    private static readonly CameraMode[] LaptopModes =
    [
        new(1280, 720, "MJPG", 30), new(640, 480, "MJPG", 30), new(1280, 720, "YUY2", 10), new(640, 480, "YUY2", 30),
    ];

    [Fact]
    public Task Fisheye_defaults_to_its_largest_mjpeg_mode() => Run(async h =>
    {
        var vm = h.NewViewModel();
        await vm.RefreshCamerasAsync();

        Assert.Equal("HD USB CAMERA", vm.SelectedCamera!.Title);
        Assert.Equal("3840 × 2160 (4K) · MJPEG · 30 fps", vm.SelectedMode!.Label);
        Assert.Equal(6, vm.Modes.Count); // 4K YUY2 at 1 fps is hidden; the 1 fps MJPEG duplicate collapses
        Assert.Empty(h.Store.Saves); // nothing chosen yet, so nothing written
    });

    [Fact]
    public Task Switching_camera_refreshes_the_modes() => Run(async h =>
    {
        var vm = h.NewViewModel();
        await vm.RefreshCamerasAsync();

        vm.SelectedCamera = vm.Cameras.First(c => c.Title == "USB2.0 HD UVC WebCam");

        Assert.Equal(
            ["1280 × 720 (720p) · MJPEG · 30 fps", "1280 × 720 (720p) · YUY2 · 10 fps · slow", "640 × 480 (VGA) · MJPEG · 30 fps", "640 × 480 (VGA) · YUY2 · 30 fps"],
            vm.Modes.Select(m => m.Label));
        Assert.Equal("1280 × 720 (720p) · MJPEG · 30 fps", vm.SelectedMode!.Label);
    });

    [Fact]
    public Task The_chosen_mode_is_remembered_per_camera() => Run(async h =>
    {
        var vm = h.NewViewModel();
        await vm.RefreshCamerasAsync();

        vm.SelectedMode = vm.Modes.First(m => m is { Width: 1920, Height: 1080 });
        Assert.Equal(new CameraMode(1920, 1080, "MJPG", 30), h.Store.Current.ModeFor(FisheyeKey));

        vm.SelectedCamera = vm.Cameras.First(c => c.Title == "USB2.0 HD UVC WebCam");
        vm.SelectedMode = vm.Modes.First(m => m is { Width: 640, FourCC: "YUY2" });
        vm.SelectedCamera = vm.Cameras.First(c => c.Title == "HD USB CAMERA");
        Assert.Equal("1920 × 1080 (1080p) · MJPEG · 30 fps", vm.SelectedMode!.Label);

        // A new run reads the file: the fisheye (last chosen) at 1080p, the laptop camera at 640 × 480 YUY2.
        var next = h.NewViewModel();
        await next.RefreshCamerasAsync();
        Assert.Equal("HD USB CAMERA", next.SelectedCamera!.Title);
        Assert.Equal("1920 × 1080 (1080p) · MJPEG · 30 fps", next.SelectedMode!.Label);
        next.SelectedCamera = next.Cameras.First(c => c.Title == "USB2.0 HD UVC WebCam");
        Assert.Equal("640 × 480 (VGA) · YUY2 · 30 fps", next.SelectedMode!.Label);
    });

    [Fact]
    public Task A_refresh_keeps_the_current_mode() => Run(async h =>
    {
        var vm = h.NewViewModel();
        await vm.RefreshCamerasAsync();
        vm.SelectedMode = vm.Modes.First(m => m is { Width: 1280, FourCC: "MJPG" });

        await vm.RefreshCamerasAsync();

        Assert.Equal("1280 × 720 (720p) · MJPEG · 30 fps", vm.SelectedMode!.Label);
    });

    [Fact]
    public Task Width_and_height_on_the_command_line_pick_the_nearest_mode_for_this_run_only() => Run(async h =>
    {
        var vm = h.NewViewModel();
        vm.ApplyStartupOptions(new AppOptions { Width = 1366, Height = 768 });
        await vm.RefreshCamerasAsync();

        Assert.Equal("1280 × 720 (720p) · MJPEG · 30 fps", vm.SelectedMode!.Label);
        Assert.Contains("nearest", vm.Status, StringComparison.Ordinal);
        Assert.Empty(h.Store.Saves);
    });

    [Fact]
    public Task Standard_capture_opens_the_chosen_mode_with_flashcap() => Run(async h =>
    {
        var vm = h.NewViewModel();
        await vm.RefreshCamerasAsync();
        vm.SelectedMode = vm.Modes.First(m => m is { Width: 640, FourCC: "YUY2" });

        await vm.StartAsync();

        var request = Assert.IsType<FlashCapSourceRequest>(h.Requests.Single());
        Assert.Equal((640, 480, "YUY2"), (request.Width, request.Height, request.FourCC));
        Assert.Equal(30, request.FramesPerSecond);
        Assert.Equal(FisheyePath, request.DeviceId);
        Assert.Equal(1, request.DeviceIndex);
    });

    [Theory]
    [InlineData(CaptureMethod.OpenCvDirectShow, CaptureBackend.DShow, 1)]
    [InlineData(CaptureMethod.OpenCvMediaFoundation, CaptureBackend.Msmf, 0)]
    public Task OpenCv_methods_open_the_backend_index_with_the_chosen_mode(CaptureMethod method, CaptureBackend backend, int index) => Run(async h =>
    {
        var vm = h.NewViewModel();
        await vm.RefreshCamerasAsync();
        vm.CaptureMethod = method;

        await vm.StartAsync();

        var request = Assert.IsType<WebcamSourceRequest>(h.Requests.Single());
        Assert.Equal((index, backend), (request.DeviceIndex, request.Backend));
        Assert.Equal(((int?)3840, (int?)2160, "MJPG"), (request.Requested.Width, request.Requested.Height, request.Requested.FourCC));
        Assert.Contains("re-compressed", vm.RecordToolTip, StringComparison.Ordinal);
    });

    [Fact]
    public Task The_capture_method_is_remembered_unless_it_came_from_the_command_line() => Run(async h =>
    {
        var vm = h.NewViewModel();
        Assert.Equal(CaptureMethod.Standard, vm.CaptureMethod);
        Assert.Equal(string.Empty, vm.CaptureMethodNote);

        vm.ApplyStartupOptions(new AppOptions { Source = "Webcam", Backend = CaptureBackend.Msmf });
        Assert.Equal((SourceKind.Camera, CaptureMethod.OpenCvMediaFoundation), (vm.Kind, vm.CaptureMethod));
        Assert.Empty(h.Store.Saves);

        vm.CaptureMethod = CaptureMethod.OpenCvDirectShow;
        Assert.Equal("OpenCvDirectShow", h.Store.Current.CaptureMethod);
        Assert.Contains("OpenCV - DirectShow", vm.CaptureMethodNote, StringComparison.Ordinal);
        Assert.Equal(CaptureMethod.OpenCvDirectShow, h.NewViewModel().CaptureMethod);

        vm.CaptureMethod = CaptureMethod.Standard;
        Assert.Null(h.Store.Current.CaptureMethod);
    });

    [Theory]
    [InlineData(null, null, null, null, null)]
    [InlineData("Camera", null, null, SourceKind.Camera, null)]
    [InlineData("camera", CaptureMethod.OpenCvDirectShow, null, SourceKind.Camera, CaptureMethod.OpenCvDirectShow)]
    [InlineData("FlashCap", null, null, SourceKind.Camera, CaptureMethod.Standard)]
    [InlineData("Webcam", null, null, SourceKind.Camera, CaptureMethod.OpenCvDirectShow)]
    [InlineData("Webcam", null, CaptureBackend.DShow, SourceKind.Camera, CaptureMethod.OpenCvDirectShow)]
    [InlineData("Webcam", null, CaptureBackend.Msmf, SourceKind.Camera, CaptureMethod.OpenCvMediaFoundation)]
    [InlineData("Webcam", null, CaptureBackend.Any, SourceKind.Camera, CaptureMethod.OpenCvMediaFoundation)]
    [InlineData("Webcam", CaptureMethod.Standard, CaptureBackend.Msmf, SourceKind.Camera, CaptureMethod.Standard)]
    [InlineData(null, null, CaptureBackend.Msmf, SourceKind.Camera, CaptureMethod.OpenCvMediaFoundation)]
    [InlineData(null, CaptureMethod.OpenCvDirectShow, null, SourceKind.Camera, CaptureMethod.OpenCvDirectShow)]
    [InlineData("Replay", null, null, SourceKind.Replay, null)]
    [InlineData("Simulator", null, null, SourceKind.Simulator, null)]
    public void Command_line_source_maps_to_the_camera_and_method(string? source, CaptureMethod? method, CaptureBackend? backend, SourceKind? kind, CaptureMethod? expected)
    {
        var mapped = StartupSource.From(source, method, backend);

        Assert.Equal((kind, expected, (string?)null), (mapped.Kind, mapped.Method, mapped.Error));
    }

    [Fact]
    public void An_unknown_source_is_reported()
    {
        var mapped = StartupSource.From("Telescope", null, null);

        Assert.Null(mapped.Kind);
        Assert.Contains("Telescope", mapped.Error, StringComparison.Ordinal);
    }

    [Fact]
    public Task Exposure_and_gain_read_as_times_and_ranges() => Run(async h =>
    {
        h.Capabilities = new CameraCapabilities([], new ValueRange(-13, 0, 1), new ValueRange(0, 255, 1), SupportsControl: true);
        var vm = h.NewViewModel();
        await vm.RefreshCamerasAsync();
        h.Succeed = true;

        await vm.StartAsync();

        Assert.True(vm.CameraControlAvailable);
        Assert.Equal(14, vm.ExposureSteps.Count);
        Assert.Equal("0.46 s  (step 0)", vm.ExposureSteps[0].Label);
        Assert.Equal("1/70 s  (step -5)", vm.ExposureSteps.Single(s => s.Value == -5).Label);
        Assert.Contains("max ≈ 0.46 s on this camera", vm.ExposureHelp, StringComparison.Ordinal);
        Assert.Equal("0–255", vm.GainRange);
        Assert.Contains("noisier", vm.GainHelp, StringComparison.Ordinal);

        vm.CameraAutoExposure = false;
        vm.CameraExposure = -5;
        Assert.Equal("≈ 1/70 s", vm.ExposureSeconds);
        vm.CameraAutoExposure = true;
        Assert.Equal("set by the camera", vm.ExposureSeconds);
        await vm.StopAsync();
    });

    /// <summary>Runs the test on a WPF dispatcher thread, as the view model runs in the app.</summary>
    private static Task Run(Func<Harness, Task> test)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await test(new Harness());
                    done.TrySetResult();
                }
                catch (Exception ex)
                {
                    done.TrySetException(ex);
                }
                finally
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private sealed class Harness : IFrameSourceFactory, IRecorderFactory, ICameraDeviceEnumerator
    {
        public MemoryStore Store { get; } = new();

        public List<SourceRequest> Requests { get; } = [];

        /// <summary>False: Create records the request and fails, so nothing is opened.</summary>
        public bool Succeed { get; set; }

        public CameraCapabilities Capabilities { get; set; } = CameraCapabilities.None;

        public MainViewModel NewViewModel() =>
            new(this, new NoDialogs(), new NoPreview(), TimeProvider.System, this, Store, this) { RecordRoot = Path.GetTempPath() };

        public IReadOnlyList<CameraDevice> List() => CameraDeviceCatalog.Build(
            [
                new(0, "USB2.0 HD UVC WebCam", LaptopPath, LaptopModes),
                new(1, "HD USB CAMERA", FisheyePath, FisheyeModes),
            ],
            [(0, "HD USB CAMERA", FisheyePath), (1, "USB2.0 HD UVC WebCam", LaptopPath)]);

        public IFrameSource Create(SourceRequest request)
        {
            Requests.Add(request);
            return Succeed ? new ControlledSource(Capabilities) : throw new NotSupportedException("test: not opened");
        }

        public IFrameRecorder Create(RecorderOptions options) => throw new NotSupportedException();
    }

    private sealed class MemoryStore : ICameraSelectionStore
    {
        public CameraPreferences Current { get; private set; } = CameraPreferences.Empty;

        public List<CameraPreferences> Saves { get; } = [];

        public CameraPreferences Load() => Current;

        public void Save(CameraPreferences preferences)
        {
            Current = preferences;
            Saves.Add(preferences);
        }
    }

    /// <summary>A started camera with control ranges and no frames.</summary>
    private sealed class ControlledSource(CameraCapabilities capabilities) : IFrameSource, ICameraControl
    {
        private readonly System.Threading.Channels.Channel<Frame> _frames = System.Threading.Channels.Channel.CreateUnbounded<Frame>();

        public event EventHandler<FrameSourceFaultedEventArgs>? Faulted
        {
            add { }
            remove { }
        }

        public string Name => "Controlled";

        public CameraCapabilities Capabilities => capabilities;

        public System.Threading.Channels.ChannelReader<Frame> Frames => _frames.Reader;

        public long DroppedFrames => 0;

        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

        public Task StopAsync()
        {
            _frames.Writer.TryComplete();
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => new(StopAsync());

        public Task<CameraSettings> ApplyAsync(CameraSettings requested) => Task.FromResult(requested);

        public Task<CameraSettings> ReadBackAsync() => Task.FromResult(new CameraSettings { AutoExposure = true, Exposure = -6, Gain = 100 });
    }

    private sealed class NoDialogs : IFileDialogService
    {
        public string? PickFile(string title, string filter) => null;

        public string? PickFolder(string title) => null;
    }

    private sealed class NoPreview : IFramePreviewRenderer
    {
        public Mat Prepare(Mat image) => new();

        public ImageSource Render(Mat prepared) => null!;
    }
}
