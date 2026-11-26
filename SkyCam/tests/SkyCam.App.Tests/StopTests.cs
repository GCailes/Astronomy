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

/// <summary>Stopping while recording: the Stop button, a source that ends by itself and closing the window.</summary>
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

    private sealed class Harness : IFrameSourceFactory, IRecorderFactory
    {
        public List<Exception> Unhandled { get; } = [];

        public List<string> Events { get; } = [];

        public FakeSource Source { get; private set; } = null!;

        public FakeRecorder? Recorder { get; private set; }

        public IFrameSource Create(SourceRequest request) => Source = new FakeSource(Events);

        public IFrameRecorder Create(RecorderOptions options) => Recorder = new FakeRecorder(options.Root, Events);

        public async Task<MainViewModel> StartRecordingAsync()
        {
            var vm = new MainViewModel(this, new NoDialogs(), new NoPreview(), TimeProvider.System, new NoCameras(), new NoStore(), this)
            {
                Kind = SourceKind.Simulator,
                RecordRoot = Path.GetTempPath(),
                IsRecording = true,
            };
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

        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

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

    private sealed class NoPreview : IFramePreviewRenderer
    {
        public Mat Prepare(Mat image) => new();

        public ImageSource Render(Mat prepared) => null!;
    }

    private sealed class NoCameras : ICameraDeviceEnumerator
    {
        public IReadOnlyList<CameraDevice> List() => [];
    }

    private sealed class NoStore : ICameraSelectionStore
    {
        public CameraSelection? Load() => null;

        public void Save(CameraSelection selection)
        {
        }
    }
}
