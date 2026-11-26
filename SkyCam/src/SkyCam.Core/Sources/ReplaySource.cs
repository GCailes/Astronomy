using System.Threading.Channels;
using SkyCam.Core.Pipeline;

namespace SkyCam.Core.Sources;

public sealed record ReplayOptions
{
    /// <summary>A video file, or a folder of images.</summary>
    public required string Path { get; init; }

    /// <summary>Playback speed: 1 = real time, 10 = ten times faster. 0 or less = as fast as possible.</summary>
    public double Speed { get; init; } = 1.0;

    /// <summary>Start again from the beginning at the end. Timestamps and sequence numbers keep increasing.</summary>
    public bool Loop { get; init; }

    /// <summary>
    /// Frame spacing for image folders whose file names don't all contain a timestamp, and for videos that don't
    /// report a frame rate.
    /// </summary>
    public TimeSpan FrameInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Timestamp of the first frame when the media has none of its own (videos, folders without timestamped
    /// names). Defaults to the <see cref="TimeProvider"/>'s current time at start.
    /// </summary>
    public DateTimeOffset? StartTimeUtc { get; init; }

    public int ChannelCapacity { get; init; } = 4;

    /// <summary>
    /// <see cref="FullChannelPolicy.Wait"/> (the default) never loses frames, which keeps tests and detector runs
    /// deterministic; playback then falls behind a slow reader and catches up when it can.
    /// A drop policy behaves like a live camera.
    /// </summary>
    public FullChannelPolicy FullPolicy { get; init; } = FullChannelPolicy.Wait;
}

/// <summary>
/// Plays a video file or an image folder as an <see cref="IFrameSource"/>, at real-time or accelerated speed.
/// </summary>
/// <remarks>
/// Frames carry the recording's own timestamps: parsed from image file names when every name contains one,
/// otherwise <see cref="ReplayOptions.StartTimeUtc"/> plus a fixed interval. Pacing uses the injected
/// <see cref="TimeProvider"/> and is anchored to the start of playback, so it does not drift.
/// </remarks>
public sealed class ReplaySource : IFrameSource
{
    private readonly ReplayOptions _options;
    private readonly TimeProvider _time;
    private readonly IReplayMedia _media;
    private readonly DropCountingChannel<Frame> _channel;
    private readonly CameraSettings _settings;
    private CancellationTokenSource? _cts;
    private Task? _run;
    private int _started;

    public ReplaySource(ReplayOptions options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        _options = options;
        _time = time;

        if (options.FrameInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "FrameInterval must be positive.");
        }

        _media = Directory.Exists(options.Path)
            ? new ImageFolderMedia(options.Path, options.FrameInterval)
            : File.Exists(options.Path)
                ? new VideoFileMedia(options.Path, options.FrameInterval)
                : throw new FileNotFoundException($"Replay path not found: '{options.Path}'.", options.Path);

        _channel = FrameChannel.Create(options.ChannelCapacity, options.FullPolicy);
        _settings = new CameraSettings
        {
            Width = _media.Width,
            Height = _media.Height,
            FramesPerSecond = 1.0 / _media.NominalInterval.TotalSeconds,
            Backend = "replay",
        };
        Name = $"Replay: {System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(options.Path))}";
        Capabilities = new CameraCapabilities([new CameraMode(_media.Width, _media.Height, null, _settings.FramesPerSecond)]);
        Description = _media.Description;
    }

    public event EventHandler<FrameSourceFaultedEventArgs>? Faulted;

    public string Name { get; }

    public string Description { get; }

    public CameraCapabilities Capabilities { get; }

    public ChannelReader<Frame> Frames => _channel.Reader;

    public long DroppedFrames => _channel.DroppedCount;

    /// <summary>Completes when playback ends (not looping), is stopped, or fails.</summary>
    public Task Completion => _run ?? Task.CompletedTask;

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
        _media.Dispose();
        _cts?.Dispose();
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var paced = _options.Speed > 0;
        var baseTime = _media.OriginalStartUtc ?? _options.StartTimeUtc ?? _time.GetUtcNow();
        var startTicks = _time.GetTimestamp();
        var loopOffset = TimeSpan.Zero;
        var lastOffset = TimeSpan.Zero;
        long sequence = 0;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (!_media.TryRead(out var image, out var offset))
                {
                    if (!_options.Loop || sequence == 0)
                    {
                        break;
                    }

                    loopOffset += lastOffset + _media.NominalInterval;
                    _media.Rewind();
                    if (!_media.TryRead(out image, out offset))
                    {
                        break;
                    }
                }

                lastOffset = offset;
                var playOffset = loopOffset + offset;
                var frame = new Frame(image!, baseTime + playOffset, sequence++, _settings);
                try
                {
                    if (paced)
                    {
                        var wait = (playOffset / _options.Speed) - _time.GetElapsedTime(startTicks);
                        if (wait > TimeSpan.Zero)
                        {
                            // Stopping cancels the wait; end quietly rather than throwing on every stop.
                            await Task.Delay(wait, _time, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                            if (ct.IsCancellationRequested)
                            {
                                frame.Dispose();
                                break;
                            }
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
