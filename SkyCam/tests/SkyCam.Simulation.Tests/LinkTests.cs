using System.Runtime.Versioning;
using System.Threading.Channels;
using OpenCvSharp;
using SkyCam.Core;
using SkyCam.Simulation.Camera;
using SkyCam.Simulation.GroundTruth;
using SkyCam.Simulation.Link;

namespace SkyCam.Simulation.Tests;

[SupportedOSPlatform("windows")]
public sealed class LinkTests : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly string _channel = $"test-{Guid.NewGuid():N}";
    private SimulationEngine _engine = null!;
    private EmulatedCamera _camera = null!;
    private SimulatorLinkServer _server = null!;

    public Task InitializeAsync()
    {
        var profile = CameraProfile.DefaultWebcam with
        {
            Modes = [new ProfileMode(320, 180, "YUY2", 30), new ProfileMode(640, 360, "MJPG", 30)],
            DefaultMode = 0,
            Quirks = new CameraQuirks { StartsInAutoExposure = false },
        };
        _engine = SimulationEngine.WithCamera(TestScenes.Options(), profile, TestScenes.Night);
        _camera = (EmulatedCamera)_engine.Capture;
        _server = new SimulatorLinkServer(
            new SimulatorLinkServerOptions { Channel = _channel, SlotCount = 3, MaxFrameBytes = profile.MaxFrameBytes },
            _camera,
            () => _camera.Capabilities);
        _engine.Scene.GroundTruthAdded += (_, r) => _server.PublishGroundTruth(r);
        _server.Start();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        _engine.Dispose();
    }

    [Fact]
    public void Ring_detects_overwritten_slots()
    {
        using var ring = FrameRing.Create(_channel + "-ring", 2, 64 * 64 * 3);
        using var reader = FrameRing.Open(ring.MapName, ring.SlotCount, ring.SlotSize);
        using var f0 = new Frame(new Mat(64, 64, MatType.CV_8UC3, Scalar.All(10)), TestScenes.Night, 0, CameraSettings.Unknown);
        using var f2 = new Frame(new Mat(64, 64, MatType.CV_8UC3, Scalar.All(20)), TestScenes.Night, 2, CameraSettings.Unknown);

        Assert.Equal(0, ring.Write(f0));
        using (var copy = reader.TryRead(0, 0))
        {
            Assert.NotNull(copy);
            Assert.True(TestScenes.Identical(f0.Image, copy));
        }

        Assert.Equal(0, ring.Write(f2));
        Assert.Null(reader.TryRead(0, 0));
        using var latest = reader.TryRead(0, 2);
        Assert.Equal(20, latest!.At<Vec3b>(5, 5).Item0);
    }

    [Fact]
    public async Task Frames_round_trip_through_shared_memory()
    {
        await using var client = await SimulatorLinkClient.ConnectAsync(_channel, Timeout);
        Assert.True(client.Capabilities.SupportsControl);
        Assert.Equal(2, client.Capabilities.Modes.Count);
        Assert.Equal("YUY2", client.Hello.Settings!.FourCC);

        var received = Channel.CreateUnbounded<Frame>();
        client.FrameReceived += f => received.Writer.TryWrite(f);
        await client.StartStreamingAsync();
        await WaitUntil(() => _server.IsStreaming);

        var sent = new List<Frame>();
        try
        {
            for (var i = 0; i < 3; i++)
            {
                var frame = _engine.RenderNext();
                sent.Add(frame);
                Assert.True(_server.PublishFrame(frame));
                using var got = await received.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
                Assert.Equal(frame.Sequence, got.Sequence);
                Assert.Equal(frame.TimestampUtc, got.TimestampUtc);
                Assert.Equal(frame.Settings, got.Settings);
                Assert.True(TestScenes.Identical(frame.Image, got.Image));
            }
        }
        finally
        {
            sent.ForEach(f => f.Dispose());
        }
    }

    [Fact]
    public async Task Ground_truth_is_forwarded()
    {
        await using var client = await SimulatorLinkClient.ConnectAsync(_channel, Timeout);
        var records = Channel.CreateUnbounded<GroundTruthRecord>();
        client.GroundTruthReceived += r => records.Writer.TryWrite(r);
        await WaitUntil(() => _server.IsClientConnected);

        var record = _engine.Inject(TestScenes.BrightMeteor(TestScenes.Night));
        var got = await records.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal(record.Id, got.Id);
        Assert.Equal(record.Track, got.Track);
    }

    [Fact]
    public async Task Camera_commands_reach_the_emulated_camera()
    {
        await using var client = await SimulatorLinkClient.ConnectAsync(_channel, Timeout);
        var applied = await client.ApplyAsync(new CameraSettings { Exposure = -1, Gain = 70, Width = 640, Height = 360 });
        Assert.Equal(-1, applied.Exposure);
        Assert.Equal(70, applied.Gain);
        Assert.Equal(640, applied.Width);
        Assert.Equal(0.5, _camera.Current.ExposureSeconds);

        var readBack = await client.ReadBackAsync();
        Assert.Equal(applied, readBack);

        using var frame = _engine.RenderNext();
        Assert.Equal(640, frame.Image.Width);
        Assert.Equal(-1, frame.Settings.Exposure);
    }

    [Fact]
    public async Task Link_source_streams_and_controls_the_camera()
    {
        await using var source = new SimulatorLinkSource(new SimulatorLinkSourceOptions { Channel = _channel });
        await source.StartAsync(CancellationToken.None);
        Assert.Equal(new ValueRange(-13, 0, 1), source.Capabilities.Exposure);
        await WaitUntil(() => _server.IsStreaming);

        var applied = await source.ApplyAsync(new CameraSettings { Exposure = -2 });
        Assert.Equal(-2, applied.Exposure);

        using var frame = _engine.RenderNext();
        _server.PublishFrame(frame);
        using var got = await source.Frames.ReadAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal(-2, got.Settings.Exposure);
        Assert.True(TestScenes.Identical(frame.Image, got.Image));

        await source.StopAsync();
        await WaitUntil(() => !_server.IsClientConnected);
    }

    [Fact]
    public async Task Server_accepts_a_new_client_after_one_leaves()
    {
        await using (var first = await SimulatorLinkClient.ConnectAsync(_channel, Timeout))
        {
            await WaitUntil(() => _server.IsClientConnected);
        }

        await WaitUntil(() => !_server.IsClientConnected);
        await using var second = await SimulatorLinkClient.ConnectAsync(_channel, Timeout);
        Assert.NotNull(second.Hello.MapName);
        Assert.Equal(-5, (await second.ReadBackAsync()).Exposure);
    }

    [Fact]
    public async Task Source_faults_when_the_simulator_closes()
    {
        await using var source = new SimulatorLinkSource(new SimulatorLinkSourceOptions { Channel = _channel });
        var faulted = new TaskCompletionSource<Exception>();
        source.Faulted += (_, e) => faulted.TrySetResult(e.Exception);
        await source.StartAsync(CancellationToken.None);
        await WaitUntil(() => _server.IsStreaming);

        await _server.DisposeAsync();
        var error = await faulted.Task.WaitAsync(Timeout);
        Assert.IsType<IOException>(error);
        await Assert.ThrowsAsync<IOException>(async () =>
        {
            await foreach (var frame in source.Frames.ReadAllAsync())
            {
                frame.Dispose();
            }
        });
    }

    [Fact]
    public async Task A_second_server_on_the_same_channel_fails_to_start()
    {
        await using var second = new SimulatorLinkServer(new SimulatorLinkServerOptions { Channel = _channel, MaxFrameBytes = 1024 }, _camera, () => _camera.Capabilities);
        Assert.ThrowsAny<IOException>(second.Start);
    }

    [Fact]
    public async Task Clear_error_when_no_simulator_is_running()
    {
        await using var source = new SimulatorLinkSource(new SimulatorLinkSourceOptions { Channel = "nobody-" + Guid.NewGuid().ToString("N"), ConnectTimeout = TimeSpan.FromMilliseconds(300) });
        var ex = await Assert.ThrowsAsync<TimeoutException>(() => source.StartAsync(CancellationToken.None));
        Assert.Contains("Start SkyCam.Simulator", ex.Message, StringComparison.Ordinal);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condition not met in time.");
            }

            await Task.Delay(10);
        }
    }
}
