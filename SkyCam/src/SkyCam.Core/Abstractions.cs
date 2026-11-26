using System.Threading.Channels;

namespace SkyCam.Core;

/// <summary>
/// A producer of frames: a real camera, a replayed recording, or the simulator.
/// </summary>
/// <remarks>
/// <para>
/// Sources are single-use: call <see cref="StartAsync"/> once, then <see cref="StopAsync"/> (or dispose). Stopping
/// completes <see cref="Frames"/>. Frames read from <see cref="Frames"/> are owned by the reader, which must dispose
/// them (see <see cref="Frame"/>). When the source fails (e.g. the device is unplugged) it raises
/// <see cref="Faulted"/> and completes <see cref="Frames"/> with the exception, so a reader's
/// <c>ReadAllAsync</c> rethrows it.
/// </para>
/// <para>
/// <see cref="DroppedFrames"/> and <see cref="Faulted"/> are additions to the §4.2 sketch, so the pipeline can report
/// drops and disconnects.
/// </para>
/// </remarks>
public interface IFrameSource : IAsyncDisposable
{
    string Name { get; }

    /// <summary>Modes and control ranges. May be <see cref="CameraCapabilities.None"/> until started.</summary>
    CameraCapabilities Capabilities { get; }

    /// <summary>Opens the device and starts delivering frames.</summary>
    /// <remarks>
    /// Cancelling <paramref name="ct"/> abandons the start: the returned task ends cancelled (or faulted) and
    /// whatever was opened is released, or is released by <see cref="StopAsync"/> / disposing, which wait for it.
    /// An open that cannot be interrupted (a native call) is released as soon as it returns.
    /// </remarks>
    Task StartAsync(CancellationToken ct);

    Task StopAsync();

    ChannelReader<Frame> Frames { get; }

    /// <summary>Frames discarded because the reader was not keeping up.</summary>
    long DroppedFrames { get; }

    event EventHandler<FrameSourceFaultedEventArgs>? Faulted;
}

public sealed class FrameSourceFaultedEventArgs(Exception exception) : EventArgs
{
    public Exception Exception { get; } = exception;
}

/// <summary>Control of a camera's settings.</summary>
public interface ICameraControl
{
    /// <summary>
    /// Applies the non-null properties of <paramref name="requested"/> and returns what the device actually accepted.
    /// </summary>
    Task<CameraSettings> ApplyAsync(CameraSettings requested);

    Task<CameraSettings> ReadBackAsync();
}

/// <summary>A detector plug-in: meteor, aurora, lightning…</summary>
/// <remarks>The detector reads (and therefore owns and must dispose) every frame from <c>frames</c>.</remarks>
public interface IDetector
{
    string Name { get; }

    IAsyncEnumerable<DetectionEvent> ProcessAsync(ChannelReader<Frame> frames, CancellationToken ct);
}

/// <summary>Something a detector found.</summary>
/// <param name="Id">Unique event id.</param>
/// <param name="Detector">Name of the detector that raised the event.</param>
/// <param name="Kind">Event type, e.g. "meteor", "aurora", "lightning".</param>
/// <param name="StartUtc">Time of the first frame in which the event was seen.</param>
/// <param name="EndUtc">Time of the last frame in which the event was seen.</param>
/// <param name="FirstSequence">Sequence number of the first frame.</param>
/// <param name="LastSequence">Sequence number of the last frame.</param>
/// <param name="Confidence">Detector confidence, 0 to 1.</param>
public sealed record DetectionEvent(
    Guid Id,
    string Detector,
    string Kind,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    long FirstSequence,
    long LastSequence,
    double Confidence)
{
    /// <summary>Detector-specific measurements (peak brightness, angular speed, …).</summary>
    public IReadOnlyDictionary<string, double>? Metrics { get; init; }

    /// <summary>Where the object was seen, in image pixels, when the detector measures it. Used for scoring.</summary>
    public IReadOnlyList<TrackPoint>? Track { get; init; }
}
