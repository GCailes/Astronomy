using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Text;
using SkyCam.Core;
using SkyCam.Simulation.GroundTruth;

namespace SkyCam.Simulation.Link;

/// <summary>
/// The main app's end of the link: connects to a running Simulator, receives frames and ground truth, and sends
/// camera commands.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SimulatorLinkClient : IAsyncDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<CameraSettings>> _pending = new();
    private readonly CancellationTokenSource _cts = new();
    private FrameRing? _ring;
    private Task? _readLoop;
    private long _nextId;
    private long _torn;

    private SimulatorLinkClient(NamedPipeClientStream pipe)
    {
        _pipe = pipe;
        _reader = new StreamReader(pipe, new UTF8Encoding(false), false, 1 << 16, leaveOpen: true);
        _writer = new StreamWriter(pipe, new UTF8Encoding(false), 1 << 16, leaveOpen: true) { NewLine = "\n" };
    }

    /// <summary>A frame arrived. The handler owns the frame and must dispose it.</summary>
    public event Action<Frame>? FrameReceived;

    public event Action<GroundTruthRecord>? GroundTruthReceived;

    /// <summary>The Simulator went away (null) or the link failed (the exception).</summary>
    public event Action<Exception?>? Disconnected;

    /// <summary>The server's greeting: name, capabilities and current settings.</summary>
    public LinkMessage Hello { get; private set; } = new() { Type = LinkMessageTypes.Hello };

    public CameraCapabilities Capabilities => Hello.Capabilities ?? CameraCapabilities.None;

    /// <summary>Frames announced but already overwritten in the ring before they could be read.</summary>
    public long TornFrames => Interlocked.Read(ref _torn);

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Connects to the Simulator serving <paramref name="channel"/> and reads its greeting.</summary>
    public static async Task<SimulatorLinkClient> ConnectAsync(string channel, TimeSpan timeout, CancellationToken ct = default)
    {
        var pipe = new NamedPipeClientStream(".", LinkProtocol.PipeName(channel), PipeDirection.InOut, PipeOptions.Asynchronous);
        SimulatorLinkClient? client = null;
        try
        {
            try
            {
                await pipe.ConnectAsync(timeout, ct).ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                throw new TimeoutException($"No Simulator is serving channel '{channel}'. Start SkyCam.Simulator first.", ex);
            }

            client = new SimulatorLinkClient(pipe);
            using var helloCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            helloCts.CancelAfter(timeout);
            var line = await client._reader.ReadLineAsync(helloCts.Token).ConfigureAwait(false)
                ?? throw new IOException("The Simulator closed the link before saying hello.");
            var hello = LinkProtocol.Deserialize(line);
            if (hello.Type != LinkMessageTypes.Hello || hello.MapName is null || hello.SlotCount is null || hello.SlotSize is null)
            {
                throw new InvalidDataException("Unexpected greeting from the Simulator.");
            }

            if (hello.Version != LinkProtocol.Version)
            {
                throw new InvalidDataException($"Simulator link version {hello.Version} is not supported (expected {LinkProtocol.Version}).");
            }

            client.Hello = hello;
            client._ring = FrameRing.Open(hello.MapName, hello.SlotCount.Value, hello.SlotSize.Value);
            client._readLoop = Task.Run(() => client.ReadLoopAsync(client._cts.Token), CancellationToken.None);
            return client;
        }
        catch
        {
            if (client is not null)
            {
                await client.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }
    }

    public Task StartStreamingAsync() => SendAsync(new LinkMessage { Type = LinkMessageTypes.Start });

    public Task StopStreamingAsync() => SendAsync(new LinkMessage { Type = LinkMessageTypes.Stop });

    public Task<CameraSettings> ApplyAsync(CameraSettings requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        return RequestAsync(new LinkMessage { Type = LinkMessageTypes.Apply, Settings = requested });
    }

    public Task<CameraSettings> ReadBackAsync() => RequestAsync(new LinkMessage { Type = LinkMessageTypes.ReadBack });

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        _pipe.Dispose(); // unblocks a pending read
        if (_readLoop is not null)
        {
            try
            {
                await _readLoop.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {
            }
        }

        foreach (var pending in _pending.Values)
        {
            pending.TrySetException(new ObjectDisposedException(nameof(SimulatorLinkClient)));
        }

        _reader.Dispose();
        try
        {
            _writer.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }

        _ring?.Dispose();
        _writeLock.Dispose();
        _cts.Dispose();
    }

    private async Task<CameraSettings> RequestAsync(LinkMessage message)
    {
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<CameraSettings>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            await SendAsync(message with { Id = id }).ConfigureAwait(false);
            return await tcs.Task.WaitAsync(RequestTimeout).ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task SendAsync(LinkMessage message)
    {
        var line = LinkProtocol.Serialize(message);
        await _writeLock.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            await _writer.WriteLineAsync(line.AsMemory(), _cts.Token).ConfigureAwait(false);
            await _writer.FlushAsync(_cts.Token).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        Exception? error = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var line = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (!string.IsNullOrWhiteSpace(line))
                {
                    Handle(LinkProtocol.Deserialize(line));
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (ObjectDisposedException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            error = ex;
        }

        foreach (var pending in _pending.Values)
        {
            pending.TrySetException(error ?? new IOException("The Simulator closed the link."));
        }

        if (!ct.IsCancellationRequested)
        {
            Disconnected?.Invoke(error);
        }
    }

    private void Handle(LinkMessage message)
    {
        switch (message.Type)
        {
            case LinkMessageTypes.Frame when message is { Slot: { } slot, Sequence: { } sequence }:
                var image = _ring!.TryRead(slot, sequence);
                if (image is null)
                {
                    Interlocked.Increment(ref _torn);
                    return;
                }

                var frame = new Frame(image, message.TimestampUtc ?? DateTimeOffset.UtcNow, sequence, message.Settings ?? CameraSettings.Unknown);
                if (FrameReceived is { } handler)
                {
                    handler(frame);
                }
                else
                {
                    frame.Dispose();
                }

                break;
            case LinkMessageTypes.GroundTruth when message.GroundTruth is { } record:
                GroundTruthReceived?.Invoke(record);
                break;
            case LinkMessageTypes.Settings when message.Id is { } id && message.Settings is { } settings:
                if (_pending.TryGetValue(id, out var tcs))
                {
                    tcs.TrySetResult(settings);
                }

                break;
            case LinkMessageTypes.Error:
                if (message.Id is { } errorId && _pending.TryGetValue(errorId, out var failed))
                {
                    failed.TrySetException(new InvalidOperationException(message.Error ?? "Simulator error."));
                }

                break;
        }
    }
}
