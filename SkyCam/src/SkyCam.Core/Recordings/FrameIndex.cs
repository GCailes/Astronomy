namespace SkyCam.Core.Recordings;

/// <summary>One recorded frame: when it was taken, where it is and what the camera was set to.</summary>
public sealed record FrameEntry
{
    public required DateTimeOffset TimestampUtc { get; init; }

    /// <summary>Full path of the image file.</summary>
    public required string Path { get; init; }

    public string FileName => System.IO.Path.GetFileName(Path);

    public long? Sequence { get; init; }

    public long? Bytes { get; init; }

    public double? Exposure { get; init; }

    public double? Gain { get; init; }

    public bool? AutoExposure { get; init; }

    /// <summary>Exposure time in seconds, when known (manual exposure on a characterised camera).</summary>
    public double? ExposureSeconds { get; init; }
}

/// <summary>
/// Missing time between two frames: from where the earlier frame's expected interval ended to the next frame.
/// </summary>
/// <param name="AfterIndex">Index of the frame before the gap.</param>
/// <param name="StartUtc">Earlier frame's time + the expected interval.</param>
/// <param name="EndUtc">The next frame's time.</param>
/// <param name="Interval">The whole interval between the two frames.</param>
public sealed record FrameGap(int AfterIndex, DateTimeOffset StartUtc, DateTimeOffset EndUtc, TimeSpan Interval)
{
    public TimeSpan Missing => EndUtc - StartUtc;
}

public sealed record FrameIndexOptions
{
    public static FrameIndexOptions Default { get; } = new();

    /// <summary>An interval longer than this many times the expected one is a gap (the recorder's rule).</summary>
    public double GapFactor { get; init; } = 1.5;

    /// <summary>The shortest expected interval (mode rate or decimation), if known.</summary>
    public TimeSpan MinimumInterval { get; init; }
}

/// <summary>
/// The frames of a session in time order, with time ↔ frame lookup, gaps and coverage.
/// </summary>
/// <remarks>
/// Gaps and coverage follow <see cref="Recording.ContinuousRecorder"/>: the expected interval after a frame is the
/// longer of <see cref="FrameIndexOptions.MinimumInterval"/> and that frame's exposure; an interval over
/// <see cref="FrameIndexOptions.GapFactor"/> × expected is a gap, and coverage is Σ min(exposure, interval) ÷ Σ interval
/// over the intervals whose exposure is known. For frames with unknown exposure (auto exposure, or a folder with no
/// CSV) the median interval is used as the expected one instead, so gaps are still found; coverage stays unknown.
/// </remarks>
public sealed class FrameIndex
{
    private readonly FrameEntry[] _frames;
    private readonly long[] _ticks;

    private FrameIndex(FrameEntry[] frames, FrameIndexOptions options)
    {
        _frames = frames;
        _ticks = frames.Select(f => f.TimestampUtc.UtcTicks).ToArray();
        Options = options;
        Analyse();
    }

    public static FrameIndex Empty { get; } = new([], FrameIndexOptions.Default);

    /// <summary>Sorts the entries by time and analyses them. Entries with the same path are kept once.</summary>
    public static FrameIndex Create(IEnumerable<FrameEntry> entries, FrameIndexOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var frames = entries
            .DistinctBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
            .OrderBy(e => e.TimestampUtc)
            .ThenBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new FrameIndex(frames, options ?? FrameIndexOptions.Default);
    }

    /// <summary>A new index with <paramref name="more"/> added (used while following a live session).</summary>
    public FrameIndex Append(IEnumerable<FrameEntry> more) => Create(_frames.Concat(more), Options);

    public FrameIndexOptions Options { get; }

    public IReadOnlyList<FrameEntry> Frames => _frames;

    public int Count => _frames.Length;

    public FrameEntry this[int index] => _frames[index];

    public DateTimeOffset? FirstUtc => _frames.Length > 0 ? _frames[0].TimestampUtc : null;

    public DateTimeOffset? LastUtc => _frames.Length > 0 ? _frames[^1].TimestampUtc : null;

    /// <summary>The last frame's time plus its expected interval: where the recording ends.</summary>
    public DateTimeOffset? EndUtc { get; private set; }

    /// <summary><see cref="EndUtc"/> − <see cref="FirstUtc"/>.</summary>
    public TimeSpan Duration => FirstUtc is { } first && EndUtc is { } end ? end - first : TimeSpan.Zero;

    public TimeSpan? MedianInterval { get; private set; }

    public IReadOnlyList<FrameGap> Gaps { get; private set; } = [];

    public TimeSpan GapTotal { get; private set; }

    public TimeSpan LargestGap { get; private set; }

    /// <summary>Σ exposure ÷ wall time (0–1) over intervals whose exposure is known; null if none are.</summary>
    public double? Coverage { get; private set; }

    public double CoveredSeconds { get; private set; }

    public double CoverageWallSeconds { get; private set; }

    /// <summary>Sum of the known frame sizes.</summary>
    public long TotalBytes { get; private set; }

    public int FramesWithKnownBytes { get; private set; }

    /// <summary>
    /// The frame showing the sky at <paramref name="instant"/>: the last frame taken at or before it (the first frame
    /// for earlier instants). In a gap this is the frame before the gap. −1 when the index is empty.
    /// </summary>
    public int IndexAt(DateTimeOffset instant)
    {
        if (_ticks.Length == 0)
        {
            return -1;
        }

        var i = Array.BinarySearch(_ticks, instant.UtcTicks);
        if (i >= 0)
        {
            // Several frames can share a tick; take the last of them.
            while (i + 1 < _ticks.Length && _ticks[i + 1] == _ticks[i])
            {
                i++;
            }

            return i;
        }

        var next = ~i;
        return Math.Max(0, next - 1);
    }

    /// <summary>The frame whose timestamp is closest to <paramref name="instant"/>; −1 when empty.</summary>
    public int NearestIndex(DateTimeOffset instant)
    {
        var i = IndexAt(instant);
        if (i < 0 || i + 1 >= _ticks.Length)
        {
            return i;
        }

        var t = instant.UtcTicks;
        return Math.Abs(_ticks[i + 1] - t) < Math.Abs(t - _ticks[i]) ? i + 1 : i;
    }

    /// <summary>The gap containing <paramref name="instant"/>, if any.</summary>
    public FrameGap? GapAt(DateTimeOffset instant)
    {
        foreach (var gap in Gaps)
        {
            if (instant >= gap.StartUtc && instant < gap.EndUtc)
            {
                return gap;
            }

            if (gap.StartUtc > instant)
            {
                break;
            }
        }

        return null;
    }

    /// <summary>Indices of the frames taken in [<paramref name="fromUtc"/>, <paramref name="toUtc"/>]; (0, −1) when none.</summary>
    public (int First, int Last) RangeIndices(DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        if (_ticks.Length == 0 || toUtc < fromUtc)
        {
            return (0, -1);
        }

        var first = Array.BinarySearch(_ticks, fromUtc.UtcTicks);
        if (first < 0)
        {
            first = ~first;
        }
        else
        {
            while (first > 0 && _ticks[first - 1] == _ticks[first])
            {
                first--;
            }
        }

        var last = IndexAt(toUtc);
        if (last >= 0 && _ticks[last] > toUtc.UtcTicks)
        {
            last--;
        }

        return first <= last ? (first, last) : (0, -1);
    }

    /// <summary>The frames taken in [<paramref name="fromUtc"/>, <paramref name="toUtc"/>].</summary>
    public IReadOnlyList<FrameEntry> Range(DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        var (first, last) = RangeIndices(fromUtc, toUtc);
        return last < first ? Array.Empty<FrameEntry>() : new ArraySegment<FrameEntry>(_frames, first, last - first + 1);
    }

    /// <summary>The expected interval after frame <paramref name="index"/> (see the class remarks).</summary>
    public TimeSpan ExpectedIntervalAfter(int index)
    {
        var exposure = _frames[index].ExposureSeconds;
        var fromExposure = exposure is { } e ? TimeSpan.FromSeconds(e) : MedianInterval ?? TimeSpan.Zero;
        return fromExposure > Options.MinimumInterval ? fromExposure : Options.MinimumInterval;
    }

    private void Analyse()
    {
        if (_frames.Length == 0)
        {
            return;
        }

        foreach (var f in _frames)
        {
            if (f.Bytes is { } b)
            {
                TotalBytes += b;
                FramesWithKnownBytes++;
            }
        }

        if (_frames.Length > 1)
        {
            var intervals = new long[_frames.Length - 1];
            for (var i = 1; i < _frames.Length; i++)
            {
                intervals[i - 1] = _ticks[i] - _ticks[i - 1];
            }

            Array.Sort(intervals);
            var mid = intervals.Length / 2;
            MedianInterval = TimeSpan.FromTicks(intervals.Length % 2 == 1 ? intervals[mid] : (intervals[mid - 1] + intervals[mid]) / 2);
        }

        var gaps = new List<FrameGap>();
        for (var i = 1; i < _frames.Length; i++)
        {
            var interval = TimeSpan.FromTicks(_ticks[i] - _ticks[i - 1]);
            if (_frames[i - 1].ExposureSeconds is { } exposure)
            {
                CoveredSeconds += Math.Min(exposure, interval.TotalSeconds);
                CoverageWallSeconds += interval.TotalSeconds;
            }

            var expected = ExpectedIntervalAfter(i - 1);
            if (expected > TimeSpan.Zero && interval > expected * Options.GapFactor)
            {
                var gap = new FrameGap(i - 1, _frames[i - 1].TimestampUtc + expected, _frames[i].TimestampUtc, interval);
                gaps.Add(gap);
                GapTotal += gap.Missing;
                LargestGap = gap.Missing > LargestGap ? gap.Missing : LargestGap;
            }
        }

        Gaps = gaps;
        Coverage = CoverageWallSeconds > 0 ? CoveredSeconds / CoverageWallSeconds : null;
        EndUtc = _frames[^1].TimestampUtc + ExpectedIntervalAfter(_frames.Length - 1);
    }
}
