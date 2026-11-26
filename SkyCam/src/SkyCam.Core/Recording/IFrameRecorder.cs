using SkyCam.Core.Storage;

namespace SkyCam.Core.Recording;

/// <summary>What the app needs from a recorder: offer frames, read the counters and stop (see <see cref="ContinuousRecorder"/>).</summary>
public interface IFrameRecorder
{
    /// <summary>Raised (on any thread) for session starts and stops, drops, the disk guard and errors.</summary>
    event EventHandler<RecorderMessageEventArgs>? Message;

    RecordingLayout Layout { get; }

    /// <summary>A snapshot of the counters; may be read from any thread.</summary>
    RecorderStats Stats { get; }

    /// <summary>Considers one frame. Called from one thread at a time, but may race <see cref="StopAsync"/> on another.</summary>
    OfferResult Offer(Frame frame);

    /// <summary>Writes what is queued, closes the session (final sidecar, CSV and log) and stops. Safe to call more than once.</summary>
    Task StopAsync();
}
