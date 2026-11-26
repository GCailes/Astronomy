using System.Runtime.Versioning;
using System.Threading.Channels;
using SkyCam.Core;
using SkyCam.Core.Pipeline;
using SkyCam.Simulation.GroundTruth;

namespace SkyCam.Simulation.Link;

public sealed record SimulatorLinkSourceOptions
{
    public string Channel { get; init; } = LinkProtocol.DefaultChannel;

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public int ChannelCapacity { get; init; } = 4;

    /// <summary>Like a live camera, the oldest frame is dropped when the reader falls behind.</summary>
    public FullChannelPolicy FullPolicy { get; init; } = FullChannelPolicy.DropOldest;
}

/// <summary>
/// Frames from the separate Simulator app (plan §5.3), received over shared memory and a named pipe. Camera
/// commands go back to the Simulator's emulated camera, so it behaves like a real camera.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SimulatorLinkSource : IFrameSource, ICameraControl
{
    private readonly SimulatorLinkSourceOptions _options;
    private readonly DropCountingChannel<Frame> _channel;
    private SimulatorLinkClient? _client;
    private int _started;

    public SimulatorLinkSource(SimulatorLinkSourceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _channel = FrameChannel.Create(options.ChannelCapacity, options.FullPolicy);
        Name = $"Simulator ({options.Channel})";
    }

    public event EventHandler<FrameSourceFaultedEventArgs>? Faulted;

    /// <summary>Ground truth for objects the Simulator injects, as it happens.</summary>
    public event EventHandler<GroundTruthRecord>? GroundTruthReceived;

    public string Name { get; private set; }

    public CameraCapabilities Capabilities => _client?.Capabilities ?? CameraCapabilities.None;

    public ChannelReader<Frame> Frames => _channel.Reader;

    public long DroppedFrames => _channel.DroppedCount + (_client?.TornFrames ?? 0);

    public Task StartAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("A frame source can only be started once.");
        }

        return StartCoreAsync(ct).CancelledUnlessStarted(ct);
    }

    /// <summary>True once streaming; false if cancelled after connecting (StopAsync then closes the link).</summary>
    private async Task<bool> StartCoreAsync(CancellationToken ct)
    {
        var client = await SimulatorLinkClient.ConnectAsync(_options.Channel, _options.ConnectTimeout, ct).ConfigureAwait(false);
        client.FrameReceived += OnFrame;
        client.GroundTruthReceived += OnGroundTruth;
        client.Disconnected += OnDisconnected;
        _client = client;
        if (client.Hello.Name is { } name)
        {
            Name = $"{name} ({_options.Channel})";
        }

        if (ct.IsCancellationRequested)
        {
            return false;
        }

        await client.StartStreamingAsync().ConfigureAwait(false);
        return true;
    }

    public async Task StopAsync()
    {
        var client = Interlocked.Exchange(ref _client, null);
        if (client is not null)
        {
            client.FrameReceived -= OnFrame;
            client.Disconnected -= OnDisconnected;
            client.GroundTruthReceived -= OnGroundTruth;
            try
            {
                await client.StopStreamingAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
            }

            await client.DisposeAsync().ConfigureAwait(false);
        }

        _channel.TryComplete();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        FrameChannel.DrainAndDispose(_channel.Reader);
    }

    public Task<CameraSettings> ApplyAsync(CameraSettings requested) =>
        (_client ?? throw new InvalidOperationException("The simulator link is not running.")).ApplyAsync(requested);

    public Task<CameraSettings> ReadBackAsync() =>
        (_client ?? throw new InvalidOperationException("The simulator link is not running.")).ReadBackAsync();

    private void OnFrame(Frame frame)
    {
        if (!_channel.TryWrite(frame))
        {
            frame.Dispose();
        }
    }

    private void OnGroundTruth(GroundTruthRecord record) => GroundTruthReceived?.Invoke(this, record);

    private void OnDisconnected(Exception? error)
    {
        var ex = new IOException("The Simulator closed the link.", error);
        _channel.TryComplete(ex);
        Faulted?.Invoke(this, new FrameSourceFaultedEventArgs(ex));
    }
}
