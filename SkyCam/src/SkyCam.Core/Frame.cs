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
/// <b>Lazy decoding.</b> A frame made with <see cref="FromEncoded"/> holds only the camera's encoded bytes (e.g. an
/// MJPEG frame) and decodes them the first time <see cref="Image"/> is read. A recorder that stores the bytes as
/// they are therefore never pays for decoding; only the live view and the detectors do, for the frames they look at.
/// </para>
/// <para>
/// This is a class rather than the record sketched in the plan (§4.2): a record's <c>with</c> expression would copy
/// the reference to the same <see cref="Mat"/>, leaving two objects that both believe they own it.
/// </para>
/// </remarks>
public sealed class Frame : IDisposable
{
    private readonly Func<ReadOnlyMemory<byte>, Mat>? _decoder;
    private readonly Lock _gate = new();
    private Mat? _image;
    private int _disposed;

    public Frame(
        Mat image,
        DateTimeOffset timestampUtc,
        long sequence,
        CameraSettings settings,
        ReadOnlyMemory<byte>? encoded = null)
        : this(timestampUtc, sequence, settings, encoded)
    {
        ArgumentNullException.ThrowIfNull(image);
        _image = image;
    }

    private Frame(
        DateTimeOffset timestampUtc,
        long sequence,
        CameraSettings settings,
        ReadOnlyMemory<byte>? encoded,
        Func<ReadOnlyMemory<byte>, Mat>? decoder = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        TimestampUtc = timestampUtc.ToUniversalTime();
        Sequence = sequence;
        Settings = settings;
        Encoded = encoded;
        _decoder = decoder;
    }

    /// <summary>
    /// A frame that holds only encoded bytes (JPEG by default) and decodes them on first access to
    /// <see cref="Image"/>. The bytes must not change afterwards; the frame and its clones share them.
    /// </summary>
    public static Frame FromEncoded(
        ReadOnlyMemory<byte> encoded,
        DateTimeOffset timestampUtc,
        long sequence,
        CameraSettings settings,
        Func<ReadOnlyMemory<byte>, Mat>? decoder = null)
    {
        if (encoded.IsEmpty)
        {
            throw new ArgumentException("Encoded bytes are empty.", nameof(encoded));
        }

        return new Frame(timestampUtc, sequence, settings, encoded, decoder ?? DecodeImage);
    }

    /// <summary>
    /// The decoded image. Valid until the frame is disposed. For a frame made with <see cref="FromEncoded"/> the
    /// first read decodes the bytes (thread-safe); a decoding failure throws <see cref="InvalidDataException"/>.
    /// </summary>
    public Mat Image
    {
        get
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            if (_image is { } image)
            {
                return image;
            }

            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(IsDisposed, this);
                return _image ??= _decoder!(Encoded!.Value);
            }
        }
    }

    /// <summary>True once <see cref="Image"/> exists (always for frames made from a <see cref="Mat"/>).</summary>
    public bool IsDecoded => Volatile.Read(ref _image) is not null;

    /// <summary>The original encoded bytes (e.g. MJPEG) when the source provides them; otherwise <c>null</c>.</summary>
    public ReadOnlyMemory<byte>? Encoded { get; }

    /// <summary>When the frame was captured (or, for replay, originally captured), in UTC.</summary>
    public DateTimeOffset TimestampUtc { get; }

    /// <summary>Monotonically increasing sequence number assigned by the source, starting at 0.</summary>
    public long Sequence { get; }

    /// <summary>The camera settings actually in effect when the frame was captured.</summary>
    public CameraSettings Settings { get; }

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>
    /// Creates an independent copy with its own image buffer. The caller owns the copy. An undecoded frame's copy
    /// shares the (immutable) encoded bytes and stays undecoded.
    /// </summary>
    public Frame Clone()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        lock (_gate)
        {
            return _image is { } image
                ? new Frame(image.Clone(), TimestampUtc, Sequence, Settings, Encoded)
                : new Frame(TimestampUtc, Sequence, Settings, Encoded, _decoder);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            lock (_gate)
            {
                _image?.Dispose();
                _image = null;
            }
        }
    }

    /// <summary>The default decoder: any format OpenCV reads (JPEG, PNG, …), as 8-bit BGR.</summary>
    public static Mat DecodeImage(ReadOnlyMemory<byte> encoded)
    {
        var image = Cv2.ImDecode(encoded.Span, ImreadModes.Color);
        if (image.Empty())
        {
            image.Dispose();
            throw new InvalidDataException($"Cannot decode a {encoded.Length}-byte frame.");
        }

        return image;
    }
}
