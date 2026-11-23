using System.Globalization;
using System.Text.RegularExpressions;
using OpenCvSharp;

namespace SkyCam.Core.Sources;

/// <summary>Sequential access to the frames of a recording, used by <see cref="ReplaySource"/>.</summary>
internal interface IReplayMedia : IDisposable
{
    string Description { get; }

    /// <summary>Timestamp of the first frame, if the media records one (e.g. parsed from file names).</summary>
    DateTimeOffset? OriginalStartUtc { get; }

    /// <summary>Spacing assumed after the last frame when looping.</summary>
    TimeSpan NominalInterval { get; }

    int Width { get; }

    int Height { get; }

    /// <summary>Reads the next frame and its offset from the first frame. Returns false at the end.</summary>
    bool TryRead(out Mat? image, out TimeSpan offset);

    void Rewind();
}

/// <summary>A folder of still images, played in timestamp order (or file-name order).</summary>
internal sealed partial class ImageFolderMedia : IReplayMedia
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff",
    };

    private readonly IReadOnlyList<(string Path, TimeSpan Offset)> _files;
    private int _next;

    public ImageFolderMedia(string folder, TimeSpan fixedInterval)
    {
        var paths = Directory.EnumerateFiles(folder)
            .Where(p => Extensions.Contains(Path.GetExtension(p)))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (paths.Count == 0)
        {
            throw new FileNotFoundException($"No images found in '{folder}'.");
        }

        var stamps = paths.Select(p => TryParseTimestamp(Path.GetFileNameWithoutExtension(p))).ToList();
        if (stamps.All(s => s is not null))
        {
            var ordered = paths.Zip(stamps, (p, s) => (Path: p, Stamp: s!.Value)).OrderBy(x => x.Stamp).ToList();
            OriginalStartUtc = ordered[0].Stamp;
            _files = ordered.Select(x => (x.Path, x.Stamp - ordered[0].Stamp)).ToList();
            NominalInterval = ordered.Count > 1 ? ordered[^1].Stamp - ordered[^2].Stamp : fixedInterval;
            TimestampsFromFileNames = true;
        }
        else
        {
            _files = paths.Select((p, i) => (p, fixedInterval * i)).ToList();
            NominalInterval = fixedInterval;
        }

        using var first = Cv2.ImRead(_files[0].Path, ImreadModes.Unchanged);
        if (first.Empty())
        {
            throw new InvalidDataException($"Cannot read image '{_files[0].Path}'.");
        }

        Width = first.Width;
        Height = first.Height;
        Description = $"{_files.Count} images in {folder}";
    }

    public string Description { get; }

    public DateTimeOffset? OriginalStartUtc { get; }

    public TimeSpan NominalInterval { get; }

    public int Width { get; }

    public int Height { get; }

    public int Count => _files.Count;

    public bool TimestampsFromFileNames { get; }

    public bool TryRead(out Mat? image, out TimeSpan offset)
    {
        if (_next >= _files.Count)
        {
            image = null;
            offset = default;
            return false;
        }

        var (path, fileOffset) = _files[_next++];
        image = Cv2.ImRead(path, ImreadModes.Unchanged);
        if (image.Empty())
        {
            image.Dispose();
            throw new InvalidDataException($"Cannot read image '{path}'.");
        }

        offset = fileOffset;
        return true;
    }

    public void Rewind() => _next = 0;

    public void Dispose()
    {
    }

    /// <summary>
    /// Parses a UTC timestamp embedded in a file name, e.g. <c>frame_20261214_021530_250</c>,
    /// <c>2026-12-14T02-15-30.250</c> or <c>sky 2026-12-14 02:15:30</c>. Returns null if none is found.
    /// </summary>
    internal static DateTimeOffset? TryParseTimestamp(string name)
    {
        var m = TimestampPattern().Match(name);
        if (!m.Success)
        {
            return null;
        }

        static int G(Match m, string n) => int.Parse(m.Groups[n].Value, CultureInfo.InvariantCulture);
        try
        {
            var t = new DateTimeOffset(G(m, "y"), G(m, "mo"), G(m, "d"), G(m, "h"), G(m, "mi"), G(m, "s"), TimeSpan.Zero);
            if (m.Groups["f"].Success)
            {
                var fraction = m.Groups["f"].Value.PadRight(7, '0')[..7];
                t = t.AddTicks(long.Parse(fraction, CultureInfo.InvariantCulture));
            }

            return t;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"(?<y>\d{4})-?(?<mo>\d{2})-?(?<d>\d{2})[T_ -]?(?<h>\d{2})[-:]?(?<mi>\d{2})[-:]?(?<s>\d{2})(?:[._-](?<f>\d{1,7}))?(?!\d)")]
    private static partial Regex TimestampPattern();
}

/// <summary>A video file read through OpenCV (FFmpeg backend).</summary>
internal sealed class VideoFileMedia : IReplayMedia
{
    private readonly VideoCapture _capture;
    private readonly string _path;
    private long _index;

    public VideoFileMedia(string path, TimeSpan fallbackInterval)
    {
        _path = path;
        _capture = new VideoCapture(path);
        if (!_capture.IsOpened())
        {
            _capture.Dispose();
            throw new InvalidDataException($"Cannot open video '{path}'.");
        }

        var fps = _capture.Get(VideoCaptureProperties.Fps);
        NominalInterval = fps is > 0 and < 1000 ? TimeSpan.FromSeconds(1.0 / fps) : fallbackInterval;
        Width = (int)_capture.Get(VideoCaptureProperties.FrameWidth);
        Height = (int)_capture.Get(VideoCaptureProperties.FrameHeight);
        Description = $"video {path}";
    }

    public string Description { get; }

    public DateTimeOffset? OriginalStartUtc => null;

    public TimeSpan NominalInterval { get; }

    public int Width { get; }

    public int Height { get; }

    public bool TryRead(out Mat? image, out TimeSpan offset)
    {
        var mat = new Mat();
        if (!_capture.Read(mat) || mat.Empty())
        {
            mat.Dispose();
            image = null;
            offset = default;
            return false;
        }

        image = mat;
        offset = NominalInterval * _index++;
        return true;
    }

    public void Rewind()
    {
        if (!_capture.Set(VideoCaptureProperties.PosFrames, 0))
        {
            throw new InvalidOperationException($"Cannot rewind video '{_path}'.");
        }

        _index = 0;
    }

    public void Dispose() => _capture.Dispose();
}
