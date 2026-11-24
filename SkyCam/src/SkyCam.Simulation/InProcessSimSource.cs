using System.Threading.Channels;
using SkyCam.Core;
using SkyCam.Core.Pipeline;
using SkyCam.Simulation.GroundTruth;

namespace SkyCam.Simulation;

public sealed record InProcessSimOptions
{
    public SceneOptions Scene { get; init; } = new();

    /// <summary>How frames are captured when no <see cref="ICaptureModel"/> is passed to the source.</summary>
    public CaptureParameters Capture { get; init; } = CaptureParameters.Default;

    /// <summary>Simulated time of the first frame. Defaults to the <see cref="TimeProvider"/>'s time at start.</summary>
    public DateTimeOffset? StartTimeUtc { get; init; }

    /// <summary>1 = real time, 60 = a minute per second. 0 or less = as fast as possible.</summary>
    public double Speed { get; init; } = 1.0;

    /// <summary>Stop after this many frames (null = run until stopped).</summary>
    public long? MaxFrames { get; init; }

    /// <summary>Stop once simulated time reaches this (e.g. a scenario's dawn).</summary>
    public DateTimeOffset? EndTimeUtc { get; init; }

    public int ChannelCapacity { get; init; } = 4;

    /// <summary>
    /// <see cref="FullChannelPolicy.Wait"/> (default) never drops frames, so tests and detector runs are
    /// deterministic. A drop policy behaves like a live camera.
    /// </summary>
    public FullChannelPolicy FullPolicy { get; init; } = FullChannelPolicy.Wait;

    /// <summary>If set, ground truth is appended to this JSON-lines file as objects are added.</summary>
    public string? GroundTruthPath { get; init; }
}

/// <summary>
/// Runs the scene engine in-process as an <see cref="IFrameSource"/> (plan §5.3). Used by unit tests, the
/// headless runner and the Simulator app. Pacing uses the injected <see cref="TimeProvider"/>.
/// </summary>
/// <remarks>
/// Simulated time advances by the capture model's frame interval per frame, whatever the speed. Pause, single
/// steps and speed changes are supported while running. When the capture model is an
/// <see cref="ICameraControl"/> (an emulated camera), the source passes camera commands through to it.
/// </remarks>
public sealed class InProcessSimSource : IFrameSource, ICameraControl
{
    private readonly InProcessSimOptions _options;
    private readonly TimeProvider _time;
    private readonly DropCountingChannel<Frame> _channel;
    private readonly SemaphoreSlim _wake = new(0);
    private readonly GroundTruthWriter? _groundTruthWriter;
    private readonly bool _ownsEngine;
    private CancellationTokenSource? _cts;
    private Task? _run;
    private int _started;
    private volatile bool _paused;
    private int _pendingSteps;
    private double _speed;
    private int _resync = 1;

    public InProcessSimSource(InProcessSimOptions options, TimeProvider time, ICaptureModel? capture = null)
        : this(options, time, CreateEngine(options, time, capture), ownsEngine: true)
    {
    }

    /// <summary>Runs an existing engine (e.g. one the Simulator app also injects into).</summary>
    public InProcessSimSource(InProcessSimOptions options, TimeProvider time, SimulationEngine engine, bool ownsEngine = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(engine);
        _options = options;
        _time = time;
        _speed = options.Speed;
        Engine = engine;
        _ownsEngine = ownsEngine;
        _channel = FrameChannel.Create(options.ChannelCapacity, options.FullPolicy);
        if (options.GroundTruthPath is { } path)
        {
            _groundTruthWriter = new GroundTruthWriter(path);
            engine.Scene.GroundTruthAdded += OnGroundTruthAdded;
        }

        var capture = engine.Capture.Current;
        Name = $"Simulated sky (seed {engine.Scene.Options.Seed})";
        Capabilities = engine.Capture is IHasCapabilities withCapabilities
            ? withCapabilities.Capabilities
            : new CameraCapabilities([new CameraMode(capture.Width, capture.Height, null, 1 / engine.Capture.FrameInterval.TotalSeconds)]);
    }

    public event EventHandler<FrameSourceFaultedEventArgs>? Faulted;

    public string Name { get; }

    public CameraCapabilities Capabilities { get; }

    public SimulationEngine Engine { get; }

    public ChannelReader<Frame> Frames => _channel.Reader;

    public long DroppedFrames => _channel.DroppedCount;

    /// <summary>Completes when the source stops, reaches <see cref="InProcessSimOptions.MaxFrames"/> or fails.</summary>
    public Task Completion => _run ?? Task.CompletedTask;

    /// <summary>Playback speed; 0 or less = as fast as possible. Can be changed while running.</summary>
    public double Speed
    {
        get => Volatile.Read(ref _speed);
        set
        {
            Volatile.Write(ref _speed, value);
            Volatile.Write(ref _resync, 1);
            _wake.Release();
        }
    }

    public bool IsPaused => _paused;

    public void Pause() => _paused = true;

    public void Resume()
    {
        _paused = false;
        Volatile.Write(ref _resync, 1);
        _wake.Release();
    }

    /// <summary>While paused, renders exactly one more frame.</summary>
    public void Step()
    {
        Interlocked.Increment(ref _pendingSteps);
        _wake.Release();
    }

    public Task StartAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("A frame source can only be started once.");
        }

        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _cts.Token;
        _run = Task.Run(() => RunAsync(token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        if (_cts is null || _run is null)
        {
            _channel.TryComplete();
            return;
        }

        await _cts.CancelAsync().ConfigureAwait(false);
        await _run.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        FrameChannel.DrainAndDispose(_channel.Reader);
        if (_groundTruthWriter is not null)
        {
            Engine.Scene.GroundTruthAdded -= OnGroundTruthAdded;
            _groundTruthWriter.Dispose();
        }

        if (_ownsEngine)
        {
            Engine.Dispose();
        }

        _cts?.Dispose();
        _wake.Dispose();
    }

    public Task<CameraSettings> ApplyAsync(CameraSettings requested) =>
        Engine.Capture is ICameraControl control
            ? control.ApplyAsync(requested)
            : Task.FromResult(Engine.Capture.Settings);

    public Task<CameraSettings> ReadBackAsync() =>
        Engine.Capture is ICameraControl control
            ? control.ReadBackAsync()
            : Task.FromResult(Engine.Capture.Settings);

    private static SimulationEngine CreateEngine(InProcessSimOptions options, TimeProvider time, ICaptureModel? capture)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        return new SimulationEngine(
            new SkyScene(options.Scene),
            capture ?? new FixedCapture(options.Capture),
            options.StartTimeUtc ?? time.GetUtcNow());
    }

    private void OnGroundTruthAdded(object? sender, GroundTruthRecord record) => _groundTruthWriter?.Write(record);

    private async Task RunAsync(CancellationToken ct)
    {
        long produced = 0;
        long anchorTicks = 0;
        var anchorSim = default(DateTimeOffset);

        try
        {
            while (!ct.IsCancellationRequested
                && (_options.MaxFrames is not { } max || produced < max)
                && (_options.EndTimeUtc is not { } end || Engine.SimTimeUtc < end))
            {
                var stepping = false;
                if (_paused)
                {
                    if (Interlocked.Decrement(ref _pendingSteps) < 0)
                    {
                        Interlocked.Increment(ref _pendingSteps);
                        await _wake.WaitAsync(ct).ConfigureAwait(false);
                        continue;
                    }

                    stepping = true;
                }

                if (Interlocked.Exchange(ref _resync, 0) == 1)
                {
                    anchorTicks = _time.GetTimestamp();
                    anchorSim = Engine.SimTimeUtc;
                }

                var frame = Engine.RenderNext();
                produced++;
                try
                {
                    var speed = Speed;
                    if (!stepping && speed > 0)
                    {
                        // Deliver when the exposure would have finished, anchored to avoid drift.
                        var due = (Engine.SimTimeUtc - anchorSim) / speed;
                        var wait = due - _time.GetElapsedTime(anchorTicks);
                        if (wait > TimeSpan.Zero)
                        {
                            await Task.Delay(wait, _time, ct).ConfigureAwait(false);
                        }
                    }

                    if (_options.FullPolicy == FullChannelPolicy.Wait)
                    {
                        await _channel.WriteAsync(frame, ct).ConfigureAwait(false);
                    }
                    else if (!_channel.TryWrite(frame))
                    {
                        frame.Dispose();
                    }
                }
                catch
                {
                    frame.Dispose();
                    throw;
                }
            }

            _channel.TryComplete();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _channel.TryComplete();
        }
        catch (Exception ex)
        {
            _channel.TryComplete(ex);
            Faulted?.Invoke(this, new FrameSourceFaultedEventArgs(ex));
        }
    }
}

/// <summary>A capture model that can describe its modes and control ranges (e.g. an emulated camera).</summary>
public interface IHasCapabilities
{
    CameraCapabilities Capabilities { get; }
}
