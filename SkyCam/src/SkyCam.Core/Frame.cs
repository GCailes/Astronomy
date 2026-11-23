using OpenCvSharp;

namespace SkyCam.Core;

/// <summary>
/// One captured (or replayed, or simulated) image plus the metadata needed to interpret it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Ownership.</b> A <see cref="Frame"/> owns its <see cref="Image"/> (a native OpenCV buffer) and must be
/// disposed exactly once by whoever owns it at the time:
/// </para>
/// <list type="bullet">
/// <item>The source that creates a frame owns it until it is written into a channel.</item>
/// <item>Once a frame is read from a channel (e.g. <see cref="IFrameSource.Frames"/>), the reader owns it and must
/// dispose it, or hand it on to another owner.</item>
/// <item>Frames that a bounded channel drops because it is full are disposed by the channel
/// (see <see cref="Pipeline.FrameChannel"/>).</item>
/// <item>A consumer that needs to keep or fan out a frame beyond its own lifetime calls <see cref="Clone"/>.</item>
/// </list>
/// <para>
/// This is a class rather than the record sketched in the plan (§4.2): a record's <c>with</c> expression would copy
/// the reference to the same <see cref="Mat"/>, leaving two objects that both believe they own it.
/// </para>
/// </remarks>
public sealed class Frame : IDisposable
{
    private int _disposed;

    public Frame(
        Mat image,
        DateTimeOffset timestampUtc,
        long sequence,
        CameraSettings settings,
        ReadOnlyMemory<byte>? encoded = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(settings);
        Image = image;
        TimestampUtc = timestampUtc.ToUniversalTime();
        Sequence = sequence;
        Settings = settings;
        Encoded = encoded;
    }

    /// <summary>The decoded image. Valid until the frame is disposed.</summary>
    public Mat Image { get; }

    /// <summary>The original encoded bytes (e.g. MJPEG) when the source provides them; otherwise <c>null</c>.</summary>
    public ReadOnlyMemory<byte>? Encoded { get; }

    /// <summary>When the frame was captured (or, for replay, originally captured), in UTC.</summary>
    public DateTimeOffset TimestampUtc { get; }

    /// <summary>Monotonically increasing sequence number assigned by the source, starting at 0.</summary>
    public long Sequence { get; }

    /// <summary>The camera settings actually in effect when the frame was captured.</summary>
    public CameraSettings Settings { get; }

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>Creates an independent copy with its own image buffer. The caller owns the copy.</summary>
    public Frame Clone()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        return new Frame(Image.Clone(), TimestampUtc, Sequence, Settings, Encoded);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            Image.Dispose();
        }
    }
}
