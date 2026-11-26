namespace SkyCam.Core.Recording;

/// <summary>
/// Picks frames to keep so the kept stream runs at about a target rate, using frame timestamps (not arrival
/// times), so replayed or simulated footage decimates the same way as live capture.
/// </summary>
/// <remarks>
/// Kept frames follow a fixed grid of due times (first kept frame + k × interval), so the long-run rate is exact
/// even when the camera's own interval doesn't divide the target (e.g. 2.13 fps in, 1 fps out). A frame up to
/// <see cref="Tolerance"/> early still counts, so timestamp jitter at matching rates doesn't skip frames. After a
/// gap longer than one interval the grid restarts at the next frame rather than bursting to catch up.
/// </remarks>
public sealed class FrameDecimator
{
    private DateTimeOffset? _nextDue;

    /// <param name="targetFps">Frames per second to keep. Zero or less keeps every frame.</param>
    public FrameDecimator(double targetFps)
    {
        if (double.IsNaN(targetFps) || double.IsInfinity(targetFps))
        {
            throw new ArgumentOutOfRangeException(nameof(targetFps));
        }

        TargetFps = targetFps;
        Interval = targetFps > 0 ? TimeSpan.FromSeconds(1.0 / targetFps) : TimeSpan.Zero;
        Tolerance = Interval / 10;
    }

    public double TargetFps { get; }

    /// <summary>Spacing between kept frames; zero when every frame is kept.</summary>
    public TimeSpan Interval { get; }

    /// <summary>How early a frame may be and still be kept: a tenth of the interval.</summary>
    public TimeSpan Tolerance { get; }

    public bool KeepsAll => Interval <= TimeSpan.Zero;

    /// <summary>Returns true if the frame stamped <paramref name="timestampUtc"/> should be kept.</summary>
    public bool ShouldKeep(DateTimeOffset timestampUtc)
    {
        if (KeepsAll)
        {
            return true;
        }

        if (_nextDue is not { } due)
        {
            _nextDue = timestampUtc + Interval;
            return true;
        }

        if (timestampUtc < due - Tolerance)
        {
            return false;
        }

        var next = due + Interval;
        _nextDue = next <= timestampUtc ? timestampUtc + Interval : next;
        return true;
    }

    /// <summary>Forgets the grid, so the next frame is kept (used when a new recording session starts).</summary>
    public void Reset() => _nextDue = null;
}
