using System.IO;
using System.Threading.Channels;
using System.Windows.Media;
using System.Windows.Threading;
using OpenCvSharp;
using SkyCam.App.Services;
using SkyCam.App.ViewModels;
using SkyCam.Core;
using SkyCam.Core.Devices;
using SkyCam.Core.Pipeline;
using SkyCam.Core.Recording;
using SkyCam.Core.Sources;
using SkyCam.Core.Storage;
using SkyCam.Presentation;

namespace SkyCam.App.Tests;

/// <summary>Stopping while starting or recording: the Stop button, a source that ends by itself and closing the window.</summary>
public sealed class StopTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The crash this guards against: a source whose Frames channel completes before its StopAsync returns (the
    /// OpenCV webcam) let the frame reader report "source finished", which started a second stop that disposed the
    /// first stop's CancellationTokenSource; Stop then threw ObjectDisposedException into the dispatcher.
    /// </summary>
    [Fact]
    public Task Stop_while_recording_stops_recorder_then_source_once_without_exceptions() => OnDispatcher(async h =>
    {
        var vm = await h.StartRecordingAsync();

        vm.StopCommand.Execute(null); // as the button does: a failure goes to the dispatcher, not to this test

        // Hold the recorder's stop until the source has been told to finish, so the reader sees its channel end.
        await WaitFor(() => h.Recorder!.StopCalls > 0 || h.Source.StopCalls > 0);
        h.Source.ReleaseStop.TrySetResult();
        await Task.Delay(100);
        h.Recorder!.ReleaseStop.TrySetResult();
        await WaitFor(() => !vm.IsRunning && !vm.StopCommand.IsRunning);
        await Task.Delay(100); // let any posted "source ended" callback run

        Assert.Empty(h.Unhandled);
        Assert.Equal(1, h.Recorder.StopCalls);
        Assert.Equal(1, h.Source.StopCalls);
        Assert.Equal(["recorder stopped", "source stopping", "source stopped", "source disposed"], h.Events);
        Assert.Equal("Stopped", vm.Status);
        Assert.StartsWith("Stopped.", vm.RecordStatus, StringComparison.Ordinal);
    });

    [Fact]
    public Task Record_off_then_stop_stops_each_once() => OnDispatcher(async h =>
    {
        var vm = await h.StartRecordingAsync();
        h.Recorder!.ReleaseStop.TrySetResult();
        h.Source.ReleaseStop.TrySetResult();

        vm.IsRecording = false;
        vm.StopCommand.Execute(null);
        await WaitFor(() => !vm.IsRunning && !vm.StopCommand.IsRunning);
        await Task.Delay(100);

        Assert.Empty(h.Unhandled);
        Assert.Equal(1, h.Recorder.StopCalls);
        Assert.Equal(1, h.Source.StopCalls);
        Assert.Equal("Stopped", vm.Status);
    });

    [Fact]
    public Task Closing_the_window_while_stopping_shares_the_stop() => OnDispatcher(async h =>
    {
        var vm = await h.StartRecordingAsync();

        vm.StopCommand.Execute(null);
        var dispose = vm.DisposeAsync().AsTask(); // the window closes while Stop is still running
        await WaitFor(() => h.Recorder!.StopCalls > 0);
        h.Recorder!.ReleaseStop.TrySetResult();
        h.Source.ReleaseStop.TrySetResult();
        await dispose.WaitAsync(Timeout);
        await WaitFor(() => !vm.StopCommand.IsRunning);

        Assert.Empty(h.Unhandled);
        Assert.Equal(1, h.Recorder.StopCalls);
        Assert.Equal(1, h.Source.StopCalls);
        Assert.Equal(1, h.Source.DisposeCalls);
        Assert.False(vm.IsRunning);
    });

    [Fact]
    public Task A_source_that_ends_by_itself_stops_the_recorder_and_says_so() => OnDispatcher(async h =>
    {
        var vm = await h.StartRecordingAsync();
        h.Recorder!.ReleaseStop.TrySetResult();
        h.Source.ReleaseStop.TrySetResult();

        h.Source.Finish(); // e.g. a replay reaching its end
        await WaitFor(() => !vm.IsRunning);
        await Task.Delay(100);

        Assert.Empty(h.Unhandled);
        Assert.Equal(1, h.Recorder.StopCalls);
        Assert.Equal(["recorder stopped", "source stopping", "source stopped", "source disposed"], h.Events);
        Assert.Equal("Source finished", vm.Status);
    });

    /// <summary>
    /// The bug: Stop during a slow open found no source yet, said "stopped" and re-enabled Start, then the open
    /// finished and the camera ran (and recorded) with nothing owning it.
    /// </summary>
    [Fact]
    public Task Stop_during_a_slow_start_cancels_it_and_says_stopped_only_once_the_device_is_released() => OnDispatcher(async h =>
    {
        var open = h.SlowOpen();
        var vm = h.NewViewModel(recording: true);

        vm.StartCommand.Execute(null);
        await WaitFor(() => h.Sources.Count == 1 && h.Source.StartCalls == 1);
        Assert.Equal(RunState.Starting, vm.State);
        Assert.True(vm.StopCommand.CanExecute(null), "Stop must be enabled while starting.");
        Assert.False(vm.StartCommand.CanExecute(null));

        vm.StopCommand.Execute(null);
        await WaitFor(() => h.Source.StartToken.IsCancellationRequested);
        await Task.Delay(100);

        // The open is still blocking: not stopped yet, and Start stays disabled.
        Assert.Equal(RunState.Stopping, vm.State);
        Assert.True(vm.IsRunning);
        Assert.Equal("Stopping…", vm.Status);
        Assert.False(vm.StartCommand.CanExecute(null));
        Assert.Equal(0, h.Source.DisposeCalls);

        open.SetResult(); // the open returns; the source sees the cancellation and releases
        await WaitFor(() => vm.State == RunState.Stopped && !vm.StopCommand.IsRunning && !vm.StartCommand.IsRunning);
        await Task.Delay(100);

        Assert.Empty(h.Unhandled);
        Assert.Equal(1, h.Source.DisposeCalls);
        Assert.Null(h.Recorder); // never started for the cancelled run
        Assert.False(vm.IsRunning);
        Assert.Equal("Stopped", vm.Status);
        Assert.True(vm.StartCommand.CanExecute(null));
    });

    [Fact]
    public Task Closing_the_window_during_a_slow_start_cancels_it_and_releases_the_device() => OnDispatcher(async h =>
    {
        var open = h.SlowOpen();
        var vm = h.NewViewModel(recording: true);

        vm.StartCommand.Execute(null);
        await WaitFor(() => h.Sources.Count == 1 && h.Source.StartCalls == 1);

        var dispose = vm.DisposeAsync().AsTask();
        await WaitFor(() => h.Source.StartToken.IsCancellationRequested);
        await Task.Delay(100);
        Assert.False(dispose.IsCompleted, "Closing must wait for the open to return and the device to be released.");

        open.SetResult();
        await dispose.WaitAsync(Timeout);
        await WaitFor(() => !vm.StartCommand.IsRunning);

        Assert.Empty(h.Unhandled);
        Assert.Equal(1, h.Source.DisposeCalls);
        Assert.Null(h.Recorder);
        Assert.Equal(RunState.Stopped, vm.State);
        Assert.False(vm.StartCommand.CanExecute(null)); // shut down: no new run
    });

    [Fact]
    public Task Start_stop_start_quickly_ignores_start_while_stopping_then_runs_a_fresh_source() => OnDispatcher(async h =>
    {
        var open = h.SlowOpen();
        var vm = h.NewViewModel(recording: false);

        vm.StartCommand.Execute(null);
        await WaitFor(() => h.Sources.Count == 1 && h.Source.StartCalls == 1);
        vm.StopCommand.Execute(null);
        await WaitFor(() => vm.State == RunState.Stopping);

        // Start again while the first start is still unwinding: ignored, not queued behind it.
        vm.StartCommand.Execute(null);
        await vm.StartAsync();
        Assert.Single(h.Sources);

        open.SetResult();
        await WaitFor(() => vm.State == RunState.Stopped && !vm.StopCommand.IsRunning);
        Assert.Equal(1, h.Sources[0].DisposeCalls);

        h.StartBehaviour = null; // the next source opens at once
        await vm.StartCommand.ExecuteAsync(null);
        Assert.Equal(RunState.Running, vm.State);
        Assert.Equal("Running", vm.Status);
        Assert.Equal(2, h.Sources.Count);
        Assert.Equal(0, h.Sources[1].DisposeCalls);

        h.Sources[1].Push(1);
        await WaitFor(() => vm.FramesReceived == 1); // the new run is the one being read

        await vm.StopCommand.ExecuteAsync(null);
        Assert.Empty(h.Unhandled);
        Assert.Equal(1, h.Sources[1].DisposeCalls);
        Assert.Equal(RunState.Stopped, vm.State);
    });

    [Fact]
    public Task A_start_that_fails_after_stop_was_pressed_ends_stopped_without_errors() => OnDispatcher(async h =>
    {
        var open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.QuickStops = true;
        h.StartBehaviour = async _ =>
        {
            await open.Task;
            throw new InvalidOperationException("Cannot open camera 0.");
        };
        var vm = h.NewViewModel(recording: true);

        vm.StartCommand.Execute(null);
        await WaitFor(() => h.Sources.Count == 1 && h.Source.StartCalls == 1);
        vm.StopCommand.Execute(null);
        await WaitFor(() => h.Source.StartToken.IsCancellationRequested);

        open.SetResult();
        await WaitFor(() => vm.State == RunState.Stopped && !vm.StopCommand.IsRunning && !vm.StartCommand.IsRunning);
        await Task.Delay(100);

        Assert.Empty(h.Unhandled);
        Assert.Equal(1, h.Source.DisposeCalls);
        Assert.Null(h.Recorder);
        Assert.Equal("Stopped", vm.Status); // the user asked to stop; the late failure is only logged
    });

    [Fact]
    public Task A_start_that_fails_by_itself_says_why_and_releases_the_source() => OnDispatcher(async h =>
    {
        h.QuickStops = true;
        h.StartBehaviour = _ => Task.FromException(new InvalidOperationException("Cannot open camera 0."));
        var vm = h.NewViewModel(recording: true);

        await vm.StartCommand.ExecuteAsync(null);

        Assert.Empty(h.Unhandled);
        Assert.Equal(RunState.Stopped, vm.State);
        Assert.Equal("Could not start: Cannot open camera 0.", vm.Status);
        Assert.Equal(1, h.Source.DisposeCalls);
        Assert.Null(h.Recorder);
        Assert.True(vm.StartCommand.CanExecute(null));
    });

    [Fact]
    public Task Recording_switches_to_the_quiet_view_where_no_picture_is_made() => OnDispatcher(async h =>
    {
        var vm = await h.StartRecordingAsync();

        Assert.True(vm.IsQuietView);
        Assert.Equal(0, h.Prepares);
        Assert.Null(vm.LiveImage);

        vm.ToggleQuietViewCommand.Execute(null); // Show picture
        Assert.False(vm.IsQuietView);
        h.Source.Push(10);
        await WaitFor(() => h.Prepares > 0);

        h.Recorder!.ReleaseStop.TrySetResult();
        h.Source.ReleaseStop.TrySetResult();
        await vm.StopCommand.ExecuteAsync(null);
        Assert.Empty(h.Unhandled);
    });

    [Fact]
    public Task The_dark_schedule_goes_to_the_recorder() => OnDispatcher(async h =>
    {
        h.QuickStops = true;
        var vm = h.NewViewModel(recording: false);
        vm.RecordOnSchedule = true;
        vm.SiteLatitude = 51.2;
        vm.SiteLongitude = -0.8;
        vm.SunAltitude = -18;
        vm.IsRecording = true;

        await vm.StartCommand.ExecuteAsync(null);
        await WaitFor(() => h.Recorder is not null);

        var schedule = Assert.IsType<SunBelowSchedule>(h.LastOptions!.Schedule);
        Assert.Equal(51.2, schedule.LatitudeDeg);
        Assert.Equal(-0.8, schedule.LongitudeDeg);
        Assert.Equal(-18, schedule.SunAltitudeDeg);
        Assert.StartsWith(schedule.IsActive(DateTimeOffset.UtcNow) ? "Dark now" : "Waiting for dark", vm.ScheduleSummary, StringComparison.Ordinal);

        h.Recorder!.ReleaseStop.TrySetResult();
        await vm.StopCommand.ExecuteAsync(null);
    });

    [Fact]
    public Task A_site_out_of_range_does_not_record_and_says_why() => OnDispatcher(async h =>
    {
        h.QuickStops = true;
        var vm = h.NewViewModel(recording: false);
        vm.RecordOnSchedule = true;
        vm.SiteLatitude = 95;
        vm.IsRecording = true;

        await vm.StartCommand.ExecuteAsync(null);
        await WaitFor(() => !vm.IsRecording);

        Assert.Null(h.Recorder);
        Assert.StartsWith("Could not record: The site is not valid", vm.RecordStatus, StringComparison.Ordinal);
        await vm.StopCommand.ExecuteAsync(null);
    });

    [Fact]
    public Task A_camera_that_drops_out_while_recording_is_reconnected() => OnDispatcher(async h =>
    {
        h.QuickStops = true;
        h.Cameras.Add(Fisheye());
        var vm = h.NewViewModel(recording: true);
        vm.Kind = SourceKind.Camera;
        await vm.RefreshCamerasAsync();
        await vm.StartCommand.ExecuteAsync(null);
        await WaitFor(() => h.Recorder is not null);
        var first = h.Recorder!;
        first.ReleaseStop.TrySetResult();

        h.Source.Finish(); // unplugged
        await WaitFor(() => vm.IsReconnecting);
        Assert.Equal(RunState.Stopped, vm.State);
        Assert.Equal("Camera lost: reconnecting", vm.RecordingHeadline);

        await WaitFor(() => h.Sources.Count == 2 && vm.State == RunState.Running && h.Recorder != first);
        await WaitFor(() => !vm.IsReconnecting);
        Assert.True(vm.IsRecording);
        Assert.StartsWith("Reconnected to Fake", vm.Status, StringComparison.Ordinal);

        h.Recorder!.ReleaseStop.TrySetResult();
        await vm.StopCommand.ExecuteAsync(null);
        Assert.Empty(h.Unhandled);
    });

    [Fact]
    public Task Stop_while_reconnecting_ends_the_retries() => OnDispatcher(async h =>
    {
        h.QuickStops = true;
        h.Cameras.Add(Fisheye());
        var vm = h.NewViewModel(recording: true);
        vm.Kind = SourceKind.Camera;
        await vm.RefreshCamerasAsync();
        await vm.StartCommand.ExecuteAsync(null);
        await WaitFor(() => h.Recorder is not null);
        h.Recorder!.ReleaseStop.TrySetResult();

        h.Source.Finish();
        await WaitFor(() => vm.IsReconnecting);
        await vm.StopCommand.ExecuteAsync(null);
        Assert.False(vm.IsReconnecting);

        await Task.Delay(MainViewModel.ReconnectFirstDelay + TimeSpan.FromSeconds(1));
        Assert.Single(h.Sources);
        Assert.Equal(RunState.Stopped, vm.State);
        Assert.Empty(h.Unhandled);
    });

    private static CameraDevice Fisheye() =>
        CameraDeviceCatalog.Build(
            [new(0, "HD USB CAMERA", @"\\?\usb#vid_32e4&pid_0317#test", [new CameraMode(3840, 2160, "MJPG", 30)])],
            [(0, "HD USB CAMERA", @"\\?\usb#vid_32e4&pid_0317#test")])[0];

    private static async Task WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for a condition.");
            await Task.Delay(10);
        }
    }

    /// <summary>Runs <paramref name="test"/> on a WPF dispatcher thread, as the app's view model runs.</summary>
    private static Task OnDispatcher(Func<Harness, Task> test)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var harness = new Harness();
            dispatcher.UnhandledException += (_, e) =>
            {
                harness.Unhandled.Add(e.Exception);
                e.Handled = true;
            };
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await test(harness);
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

    private sealed class Harness : IFrameSourceFactory, IRecorderFactory, IFramePreviewRenderer, ICameraDeviceEnumerator
    {
        private int _prepares;

        /// <summary>The options of the last recorder created.</summary>
        public RecorderOptions? LastOptions { get; private set; }

        /// <summary>How many frames were decoded for the picture.</summary>
        public int Prepares => Volatile.Read(ref _prepares);

        /// <summary>The cameras listed (none unless a test adds one).</summary>
        public List<CameraDevice> Cameras { get; } = [];

        public Mat Prepare(Mat image)
        {
            Interlocked.Increment(ref _prepares);
            return new Mat();
        }

        public ImageSource Render(Mat prepared) => null!;

        public IReadOnlyList<CameraDevice> List()
        {
            lock (Cameras)
            {
                return [.. Cameras];
            }
        }

        public List<Exception> Unhandled { get; } = [];

        public List<string> Events { get; } = [];

        public FakeSource Source { get; private set; } = null!;

        /// <summary>Every source created, oldest first.</summary>
        public List<FakeSource> Sources { get; } = [];

        public FakeRecorder? Recorder { get; private set; }

        /// <summary>What the next sources do in StartAsync (null: start at once).</summary>
        public Func<CancellationToken, Task>? StartBehaviour { get; set; }

        /// <summary>Let new sources' StopAsync return at once.</summary>
        public bool QuickStops { get; set; }

        public IFrameSource Create(SourceRequest request)
        {
            Source = new FakeSource(Events) { OnStart = StartBehaviour };
            if (QuickStops)
            {
                Source.ReleaseStop.TrySetResult();
            }

            Sources.Add(Source);
            return Source;
        }

        public IFrameRecorder Create(RecorderOptions options)
        {
            LastOptions = options;
            return Recorder = new FakeRecorder(options.Root, Events);
        }

        public MainViewModel NewViewModel(bool recording) =>
            new(this, new NoDialogs(), this, TimeProvider.System, this, new NoStore(), this)
            {
                Kind = SourceKind.Simulator,
                RecordRoot = Path.GetTempPath(),
                IsRecording = recording,
            };

        /// <summary>
        /// Next sources open like an OpenCV webcam: a blocking open that ignores the token until the returned
        /// gate is set, then ends cancelled if the token was cancelled meanwhile.
        /// </summary>
        public TaskCompletionSource SlowOpen()
        {
            var open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            QuickStops = true;
            StartBehaviour = async ct =>
            {
                await open.Task;
                ct.ThrowIfCancellationRequested();
            };
            return open;
        }

        public async Task<MainViewModel> StartRecordingAsync()
        {
            var vm = NewViewModel(recording: true);
            await vm.StartCommand.ExecuteAsync(null);
            Assert.Equal("Running", vm.Status);
            await WaitFor(() => Recorder is not null);
            for (var i = 0; i < 5; i++)
            {
                Source.Push(i);
            }

            await WaitFor(() => Recorder!.Offers >= 5);
            return vm;
        }
    }

    /// <summary>
    /// Like the OpenCV webcam: StopAsync completes Frames at once but returns only when <see cref="ReleaseStop"/> is set.
    /// </summary>
    private sealed class FakeSource(List<string> events) : IFrameSource
    {
        private readonly Channel<Frame> _frames = Channel.CreateUnbounded<Frame>();

        public TaskCompletionSource ReleaseStop { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int StopCalls { get; private set; }

        public int DisposeCalls { get; private set; }

        public string Name => "Fake";

        public CameraCapabilities Capabilities => CameraCapabilities.None;

        public ChannelReader<Frame> Frames => _frames.Reader;

        public long DroppedFrames => 0;

        public event EventHandler<FrameSourceFaultedEventArgs>? Faulted
        {
            add { }
            remove { }
        }

        public Func<CancellationToken, Task>? OnStart { get; init; }

        public int StartCalls { get; private set; }

        /// <summary>The token StartAsync was given.</summary>
        public CancellationToken StartToken { get; private set; }

        public Task StartAsync(CancellationToken ct)
        {
            StartCalls++;
            StartToken = ct;
            return OnStart?.Invoke(ct) ?? Task.CompletedTask;
        }

        public void Push(int sequence) =>
            _frames.Writer.TryWrite(new Frame(new Mat(2, 2, MatType.CV_8UC3), DateTimeOffset.UtcNow, sequence, new CameraSettings(), new byte[] { 0xFF, 0xD8, 0, 0, 0 }));

        public void Finish() => _frames.Writer.TryComplete();

        private Task? _stop;

        public Task StopAsync()
        {
            StopCalls++;
            return _stop ??= StopOnceAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await (_stop ??= StopOnceAsync()).ConfigureAwait(false);
            DisposeCalls++;
            FrameChannel.DrainAndDispose(_frames.Reader);
            Record("source disposed");
        }

        private async Task StopOnceAsync()
        {
            Record("source stopping");
            _frames.Writer.TryComplete();
            await ReleaseStop.Task.ConfigureAwait(false);
            Record("source stopped");
        }

        private void Record(string e)
        {
            lock (events)
            {
                if (!events.Contains(e))
                {
                    events.Add(e);
                }
            }
        }
    }

    /// <summary>Counts offers; StopAsync returns only when <see cref="ReleaseStop"/> is set.</summary>
    private sealed class FakeRecorder(string root, List<string> events) : IFrameRecorder
    {
        private int _offers;

        public TaskCompletionSource ReleaseStop { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int StopCalls { get; private set; }

        public int Offers => Volatile.Read(ref _offers);

        public event EventHandler<RecorderMessageEventArgs>? Message
        {
            add { }
            remove { }
        }

        public RecordingLayout Layout { get; } = new(root, TimeProvider.System);

        public RecorderStats Stats => new() { FramesWritten = Offers };

        public OfferResult Offer(Frame frame)
        {
            Interlocked.Increment(ref _offers);
            return OfferResult.Queued;
        }

        public async Task StopAsync()
        {
            StopCalls++;
            await ReleaseStop.Task.ConfigureAwait(false);
            lock (events)
            {
                events.Add("recorder stopped");
            }
        }
    }

    private sealed class NoDialogs : IFileDialogService
    {
        public string? PickFile(string title, string filter) => null;

        public string? PickFolder(string title) => null;
    }

    private sealed class NoStore : ICameraSelectionStore
    {
        public CameraPreferences Load() => CameraPreferences.Empty;

        public void Save(CameraPreferences preferences)
        {
        }
    }
}
