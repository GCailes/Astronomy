using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Text;
using System.Threading.Channels;
using SkyCam.Core;
using SkyCam.Simulation.GroundTruth;

namespace SkyCam.Simulation.Link;

public sealed record SimulatorLinkServerOptions
{
    public string Channel { get; init; } = LinkProtocol.DefaultChannel;

    /// <summary>Frame slots in the shared-memory ring.</summary>
    public int SlotCount { get; init; } = 4;

    /// <summary>Largest image the ring must hold, in bytes (default: 4K BGR).</summary>
    public long MaxFrameBytes { get; init; } = 3840L * 2160 * 3;

    /// <summary>Name shown to clients.</summary>
    public string Name { get; init; } = "SkyCam Simulator";
}

/// <summary>
/// The Simulator's end of the link: serves frames and ground truth to one main-app client at a time, and passes
/// the client's camera commands to <see cref="ICameraControl"/>. Accepts a new client after one disconnects.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SimulatorLinkServer : IAsyncDisposable
{
    private const int OutgoingCapacity = 64;

    private readonly SimulatorLinkServerOptions _options;
    private readonly ICameraControl _camera;
    private readonly Func<CameraCapabilities> _capabilities;
    private readonly FrameRing _ring;
    private readonly CancellationTokenSource _cts = new();
    private Channel<string>? _outgoing;
    private Task? _acceptLoop;
    private volatile bool _connected;
    private volatile bool _streaming;
    private long _framesSent;
    private long _framesDropped;
    private int _disposed;

    public SimulatorLinkServer(SimulatorLinkServerOptions options, ICameraControl camera, Func<CameraCapabilities> capabilities)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(capabilities);
        _options = options;
        _camera = camera;
        _capabilities = capabilities;
        _ring = FrameRing.Create(options.Channel, options.SlotCount, options.MaxFrameBytes);
    }

    /// <summary>Raised when a client connects or disconnects (argument: connected).</summary>
    public event EventHandler<bool>? ConnectionChanged;

    /// <summary>Raised when the client starts or stops streaming (argument: streaming).</summary>
    public event EventHandler<bool>? StreamingChanged;

    /// <summary>Raised after the client changed camera settings (argument: what was applied).</summary>
    public event EventHandler<CameraSettings>? SettingsApplied;

    public string PipeName => LinkProtocol.PipeName(_options.Channel);

    public bool IsClientConnected => _connected;

    /// <summary>True once the connected client has sent <c>start</c> (and not <c>stop</c>).</summary>
    public bool IsStreaming => _streaming;

    public long FramesSent => Interlocked.Read(ref _framesSent);

    /// <summary>Frames not sent because the client was not keeping up with the pipe.</summary>
    public long FramesDropped => Interlocked.Read(ref _framesDropped);

    /// <summary>Starts serving. Throws <see cref="IOException"/> if another Simulator already serves this channel.</summary>
    public void Start()
    {
        if (_acceptLoop is not null)
        {
            throw new InvalidOperationException("The server is already started.");
        }

        // Create the first pipe instance here, so a clash (another Simulator on this channel) throws to the caller.
        var first = CreatePipe();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(first, _cts.Token));
    }

    /// <summary>
    /// Sends a frame to the client if it is streaming. Never blocks on a slow client: the frame is dropped instead.
    /// The caller keeps ownership of <paramref name="frame"/>.
    /// </summary>
    public bool PublishFrame(Frame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var outgoing = _outgoing;
        if (!_streaming || outgoing is null)
        {
            return false;
        }

        var slot = _ring.Write(frame);
        var message = LinkProtocol.Serialize(new LinkMessage
        {
            Type = LinkMessageTypes.Frame,
            Slot = slot,
            Sequence = frame.Sequence,
            TimestampUtc = frame.TimestampUtc,
            Settings = frame.Settings,
        });

        if (outgoing.Writer.TryWrite(message))
        {
            Interlocked.Increment(ref _framesSent);
            return true;
        }

        Interlocked.Increment(ref _framesDropped);
        return false;
    }

    /// <summary>Sends a ground-truth record to the client if one is connected.</summary>
    public void PublishGroundTruth(GroundTruthRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        _outgoing?.Writer.TryWrite(LinkProtocol.Serialize(new LinkMessage { Type = LinkMessageTypes.GroundTruth, GroundTruth = record }));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _cts.CancelAsync().ConfigureAwait(false);
        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        _ring.Dispose();
        _cts.Dispose();
    }

    private NamedPipeServerStream CreatePipe() =>
        new(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

    private async Task AcceptLoopAsync(NamedPipeServerStream first, CancellationToken ct)
    {
        NamedPipeServerStream? next = first;
        while (!ct.IsCancellationRequested)
        {
            var pipe = next ?? CreatePipe();
            next = null;
            try
            {
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                await ServeAsync(pipe, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (IOException)
            {
                // Client went away; wait for the next one.
            }
            finally
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var outgoing = Channel.CreateBounded<string>(new BoundedChannelOptions(OutgoingCapacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        });

        var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1 << 16, leaveOpen: true) { NewLine = "\n", AutoFlush = false };
        var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 1 << 16, leaveOpen: true);
        var writeLoop = WriteLoopAsync(outgoing.Reader, writer, sessionCts.Token);

        await outgoing.Writer.WriteAsync(
            LinkProtocol.Serialize(new LinkMessage
            {
                Type = LinkMessageTypes.Hello,
                Version = LinkProtocol.Version,
                Name = _options.Name,
                MapName = _ring.MapName,
                SlotCount = _ring.SlotCount,
                SlotSize = _ring.SlotSize,
                Capabilities = _capabilities(),
                Settings = await _camera.ReadBackAsync().ConfigureAwait(false),
            }),
            ct).ConfigureAwait(false);

        _outgoing = outgoing;
        _connected = true;
        ConnectionChanged?.Invoke(this, true);
        try
        {
            while (!sessionCts.Token.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(sessionCts.Token).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                var reply = await HandleAsync(LinkProtocol.Deserialize(line)).ConfigureAwait(false);
                if (reply is not null)
                {
                    await outgoing.Writer.WriteAsync(LinkProtocol.Serialize(reply), sessionCts.Token).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _outgoing = null;
            SetStreaming(false);
            _connected = false;
            outgoing.Writer.TryComplete();
            await sessionCts.CancelAsync().ConfigureAwait(false);
            try
            {
                await writeLoop.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {
            }

            reader.Dispose();
            try
            {
                await writer.DisposeAsync().ConfigureAwait(false);
            }
            catch (IOException)
            {
            }

            ConnectionChanged?.Invoke(this, false);
        }
    }

    private async Task<LinkMessage?> HandleAsync(LinkMessage message)
    {
        try
        {
            switch (message.Type)
            {
                case LinkMessageTypes.Start:
                    SetStreaming(true);
                    return null;
                case LinkMessageTypes.Stop:
                    SetStreaming(false);
                    return null;
                case LinkMessageTypes.Apply:
                    var applied = await _camera.ApplyAsync(message.Settings ?? CameraSettings.Unknown).ConfigureAwait(false);
                    SettingsApplied?.Invoke(this, applied);
                    return new LinkMessage { Type = LinkMessageTypes.Settings, Id = message.Id, Settings = applied };
                case LinkMessageTypes.ReadBack:
                    return new LinkMessage { Type = LinkMessageTypes.Settings, Id = message.Id, Settings = await _camera.ReadBackAsync().ConfigureAwait(false) };
                default:
                    return new LinkMessage { Type = LinkMessageTypes.Error, Id = message.Id, Error = $"Unknown message type '{message.Type}'." };
            }
        }
        catch (Exception ex)
        {
            return new LinkMessage { Type = LinkMessageTypes.Error, Id = message.Id, Error = ex.Message };
        }
    }

    private void SetStreaming(bool streaming)
    {
        if (_streaming != streaming)
        {
            _streaming = streaming;
            StreamingChanged?.Invoke(this, streaming);
        }
    }

    private static async Task WriteLoopAsync(ChannelReader<string> messages, StreamWriter writer, CancellationToken ct)
    {
        await foreach (var line in messages.ReadAllAsync(ct).ConfigureAwait(false))
        {
            await writer.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
            if (messages.Count == 0)
            {
                await writer.FlushAsync(ct).ConfigureAwait(false);
            }
        }
    }
}
