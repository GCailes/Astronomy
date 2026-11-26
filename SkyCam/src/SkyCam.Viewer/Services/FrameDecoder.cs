using System.Diagnostics;
using System.IO;
using OpenCvSharp;
using SkyCam.Core.Recordings;

namespace SkyCam.Viewer.Services;

/// <summary>A frame ready for display. The image travels separately (to the presenter, which owns it).</summary>
/// <param name="Index">Index in the <see cref="FrameIndex"/> it was decoded from.</param>
/// <param name="Generation">The <see cref="FrameDecoder.SetFrames"/> generation it belongs to.</param>
/// <param name="Reduction">1 for full size, 2/4/8 when decoded at reduced size.</param>
/// <param name="Stats">Brightness of the decoded image (at its decoded size).</param>
public sealed record DecodedFrame(int Index, long Generation, FrameEntry Entry, int FullWidth, int FullHeight, int Reduction, ImageStatistics Stats, TimeSpan DecodeTime);

/// <summary>
/// Decodes frames on a background thread, newest request first, and prefetches the frames around it (mostly in
/// the direction of travel) into a small cache of reduced-size images, so scrubbing and playback stay smooth at 4K.
/// </summary>
/// <remarks>
/// Frames are decoded at the largest JPEG reduction (½, ¼, ⅛) that keeps them at least <see cref="PreviewWidth"/>
/// wide; a full-size decode can be asked for (e.g. once scrubbing stops, for 100 % zoom), and isn't cached.
/// Files are read with shared access, retried while incomplete (a frame still being written).
/// </remarks>
public sealed class FrameDecoder : IDisposable
{
    private const int AheadCount = 8;
    private const int BehindCount = 3;

    private readonly Action<Mat, DecodedFrame> _deliver;
    private readonly Action<int, FrameEntry, string> _failed;
    private readonly Lock _gate = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly Thread _thread;
    private readonly Dictionary<int, CacheItem> _cache = [];
    private readonly LinkedList<int> _lru = new();

    private FrameIndex _frames = FrameIndex.Empty;
    private long _generation;
    private DecodeRequest? _request;
    private DecodeRequest? _lastServed;
    private int _prefetchStep;
    private int _fullWidth;
    private volatile bool _disposed;

    public FrameDecoder(Action<Mat, DecodedFrame> deliver, Action<int, FrameEntry, string> failed)
    {
        _deliver = deliver;
        _failed = failed;
        _thread = new Thread(Run) { IsBackground = true, Name = "Frame decoder", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>Decode at reduced size while the result is at least this wide.</summary>
    public int PreviewWidth { get; init; } = 1280;

    /// <summary>Reduced images kept for prefetching (about 6 MB each for a 4K frame at ½).</summary>
    public int CacheCapacity { get; init; } = 28;

    public long Generation => Interlocked.Read(ref _generation);

    /// <summary>
    /// Switches to another set of frames. When <paramref name="appendOnly"/> is true (the new index only adds frames
    /// after the old ones, as when following a live session) the cache is kept.
    /// </summary>
    public void SetFrames(FrameIndex frames, bool appendOnly = false)
    {
        lock (_gate)
        {
            _frames = frames;
            if (!appendOnly)
            {
                Interlocked.Increment(ref _generation);
                ClearCache();
                _request = null;
                _lastServed = null;
            }
        }
    }

    /// <summary>Asks for frame <paramref name="index"/>; replaces any request not yet started.</summary>
    /// <param name="direction">+1 when moving forward, −1 backward: where to prefetch.</param>
    public void Request(int index, bool fullResolution = false, int direction = 1)
    {
        lock (_gate)
        {
            if (index < 0 || index >= _frames.Count)
            {
                return;
            }

            _request = new DecodeRequest(index, fullResolution, direction >= 0 ? 1 : -1, _generation);
        }

        _signal.Set();
    }

    /// <summary>True when a full-size decode of the frame would show more detail than the reduced one.</summary>
    public bool WouldReduce => _fullWidth == 0 || FrameImaging.ReductionFor(_fullWidth, PreviewWidth) > 1;

    public void Dispose()
    {
        _disposed = true;
        _signal.Set();
        _thread.Join(TimeSpan.FromSeconds(2));
        lock (_gate)
        {
            ClearCache();
        }

        _signal.Dispose();
    }

    private void Run()
    {
        while (!_disposed)
        {
            DecodeRequest? request;
            lock (_gate)
            {
                request = _request;
                _request = null;
            }

            try
            {
                if (request is not null)
                {
                    Serve(request);
                    lock (_gate)
                    {
                        _lastServed = request;
                        _prefetchStep = 0;
                    }

                    continue;
                }

                if (PrefetchOne())
                {
                    continue;
                }
            }
            catch (Exception ex) when (ex is OpenCVException or OutOfMemoryException or IOException or InvalidOperationException)
            {
                Trace.TraceWarning($"Frame decoder: {ex.Message}");
            }

            _signal.WaitOne();
        }
    }

    private void Serve(DecodeRequest request)
    {
        FrameEntry entry;
        (Mat Image, DecodedFrame Frame)? hit = null;
        lock (_gate)
        {
            if (request.Generation != _generation || request.Index >= _frames.Count)
            {
                return;
            }

            entry = _frames[request.Index];
            if (!request.Full && _cache.TryGetValue(request.Index, out var cached))
            {
                Touch(request.Index);
                hit = (cached.Image.Clone(), cached.Frame);
            }
        }

        if (hit is { } h)
        {
            _deliver(h.Image, h.Frame);
            return;
        }

        var decoded = Decode(request.Index, entry, request.Full, request.Generation, attempts: 4);
        if (decoded is null)
        {
            _failed(request.Index, entry, "Could not read or decode the file (missing, or still being written).");
            return;
        }

        if (!request.Full)
        {
            AddToCache(request.Index, decoded.Value.Image.Clone(), decoded.Value.Frame);
        }

        _deliver(decoded.Value.Image, decoded.Value.Frame);
    }

    /// <summary>Decodes the next frame near the last request that isn't cached. False when there is nothing left to do.</summary>
    private bool PrefetchOne()
    {
        while (true)
        {
            int index;
            long generation;
            FrameEntry entry;
            lock (_gate)
            {
                if (_lastServed is not { } last || last.Generation != _generation || _request is not null)
                {
                    return false;
                }

                if (_prefetchStep >= AheadCount + BehindCount)
                {
                    return false;
                }

                var step = _prefetchStep++;
                index = step < AheadCount
                    ? last.Index + (last.Direction * (step + 1))
                    : last.Index - (last.Direction * (step - AheadCount + 1));
                if (index < 0 || index >= _frames.Count || _cache.ContainsKey(index))
                {
                    continue;
                }

                generation = _generation;
                entry = _frames[index];
            }

            var decoded = Decode(index, entry, full: false, generation, attempts: 1);
            if (decoded is { } d)
            {
                AddToCache(index, d.Image, d.Frame);
            }

            return true;
        }
    }

    private (Mat Image, DecodedFrame Frame)? Decode(int index, FrameEntry entry, bool full, long generation, int attempts)
    {
        var timer = Stopwatch.StartNew();
        var bytes = IsJpeg(entry.Path)
            ? SharedFile.TryReadCompleteJpeg(entry.Path, attempts)
            : SharedFile.TryReadAllBytes(entry.Path, attempts);
        if (bytes is null)
        {
            return null;
        }

        var reduction = full ? 1 : _fullWidth > 0 ? FrameImaging.ReductionFor(_fullWidth, PreviewWidth) : 2;
        var image = FrameImaging.Decode(bytes, reduction);
        if (image is null)
        {
            return null;
        }

        var fullWidth = image.Width * reduction;
        var fullHeight = image.Height * reduction;
        if (_fullWidth == 0 && reduction > 1 && FrameImaging.ReductionFor(fullWidth, PreviewWidth) < reduction)
        {
            // First frame guessed too much reduction for a small image: decode it again at the right size.
            _fullWidth = fullWidth;
            image.Dispose();
            return Decode(index, entry, full, generation, attempts);
        }

        _fullWidth = fullWidth;
        var stats = ImageStatistics.Measure(image);
        return (image, new DecodedFrame(index, generation, entry, fullWidth, fullHeight, reduction, stats, timer.Elapsed));
    }

    private static bool IsJpeg(string path) =>
        path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase);

    private void AddToCache(int index, Mat image, DecodedFrame frame)
    {
        lock (_gate)
        {
            if (frame.Generation != _generation || _cache.ContainsKey(index))
            {
                image.Dispose();
                return;
            }

            _cache[index] = new CacheItem(image, frame);
            _lru.AddFirst(index);
            while (_cache.Count > CacheCapacity && _lru.Last is { } oldest)
            {
                _lru.RemoveLast();
                if (_cache.Remove(oldest.Value, out var item))
                {
                    item.Image.Dispose();
                }
            }
        }
    }

    private void Touch(int index)
    {
        _lru.Remove(index);
        _lru.AddFirst(index);
    }

    private void ClearCache()
    {
        foreach (var item in _cache.Values)
        {
            item.Image.Dispose();
        }

        _cache.Clear();
        _lru.Clear();
    }

    private sealed record DecodeRequest(int Index, bool Full, int Direction, long Generation);

    private sealed record CacheItem(Mat Image, DecodedFrame Frame);
}
