using System.Text.Json;
using OpenCvSharp;
using SkyCam.Core.Storage;

namespace SkyCam.Core.Recordings;

/// <summary>
/// Keeps the brightest value of every pixel (per channel) over many frames: a "max-pixel" or "lighten" composite.
/// Anything that moved and was brighter than the sky (a meteor, a satellite, an aircraft) leaves its whole track in
/// one still, while the sky stays at its usual level.
/// </summary>
public sealed class MaxPixelComposite : IDisposable
{
    private Mat? _accumulator;

    public int FrameCount { get; private set; }

    /// <summary>Frames left out because their size or type didn't match the first one.</summary>
    public int Mismatched { get; private set; }

    public bool IsEmpty => _accumulator is null;

    /// <summary>The composite so far (owned by this object; clone it to keep it).</summary>
    public Mat? Image => _accumulator;

    /// <summary>Folds one image in. The caller keeps ownership of <paramref name="image"/>.</summary>
    public bool Add(Mat image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (_accumulator is null)
        {
            _accumulator = image.Clone();
            FrameCount = 1;
            return true;
        }

        if (image.Size() != _accumulator.Size() || image.Type() != _accumulator.Type())
        {
            Mismatched++;
            return false;
        }

        Cv2.Max(_accumulator, image, _accumulator);
        FrameCount++;
        return true;
    }

    /// <summary>Folds another composite in (for combining per-thread partial results).</summary>
    public void Merge(MaxPixelComposite other)
    {
        ArgumentNullException.ThrowIfNull(other);
        Mismatched += other.Mismatched;
        if (other._accumulator is null)
        {
            return;
        }

        if (_accumulator is null)
        {
            _accumulator = other._accumulator.Clone();
            FrameCount = other.FrameCount;
        }
        else if (other._accumulator.Size() == _accumulator.Size() && other._accumulator.Type() == _accumulator.Type())
        {
            Cv2.Max(_accumulator, other._accumulator, _accumulator);
            FrameCount += other.FrameCount;
        }
        else
        {
            Mismatched += other.FrameCount;
        }
    }

    /// <summary>Hands the composite over to the caller and empties this object.</summary>
    public Mat? Detach()
    {
        var image = _accumulator;
        _accumulator = null;
        return image;
    }

    public void Dispose()
    {
        _accumulator?.Dispose();
        _accumulator = null;
    }

    /// <summary>
    /// Builds a composite of <paramref name="frames"/>, decoding them at full size on several threads. Files that
    /// can't be read or decoded are skipped and counted. <paramref name="progress"/> receives the number of frames
    /// processed so far.
    /// </summary>
    public static CompositeResult Build(
        IReadOnlyList<FrameEntry> frames,
        IProgress<int>? progress = null,
        int? maxParallelism = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(frames);
        var processed = 0;
        var unreadable = 0;
        var partials = new List<MaxPixelComposite>();
        var gate = new Lock();
        var parallelism = Math.Clamp(maxParallelism ?? Environment.ProcessorCount / 2, 1, 16);

        Parallel.ForEach(
            System.Collections.Concurrent.Partitioner.Create(0, frames.Count, Math.Max(1, frames.Count / (parallelism * 4))),
            new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = ct },
            () => new MaxPixelComposite(),
            (range, state, local) =>
            {
                for (var i = range.Item1; i < range.Item2; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var bytes = SharedFile.TryReadAllBytes(frames[i].Path);
                    using var image = bytes is null ? null : FrameImaging.Decode(bytes);
                    if (image is null)
                    {
                        Interlocked.Increment(ref unreadable);
                    }
                    else
                    {
                        local.Add(image);
                    }

                    progress?.Report(Interlocked.Increment(ref processed));
                }

                return local;
            },
            local =>
            {
                lock (gate)
                {
                    partials.Add(local);
                }
            });

        using var total = new MaxPixelComposite();
        foreach (var part in partials)
        {
            total.Merge(part);
            part.Dispose();
        }

        return new CompositeResult(total.Detach(), total.FrameCount, unreadable, total.Mismatched);
    }

    /// <summary>
    /// Saves the composite as PNG with a JSON sidecar (<c>&lt;png&gt;.json</c>) describing what went into it.
    /// Returns the sidecar's path.
    /// </summary>
    public static async Task<string> SaveAsync(Mat image, string pngPath, CompositeInfo info, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentException.ThrowIfNullOrWhiteSpace(pngPath);
        ArgumentNullException.ThrowIfNull(info);
        var folder = Path.GetDirectoryName(Path.GetFullPath(pngPath));
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        var temp = pngPath + ".tmp.png";
        if (!Cv2.ImWrite(temp, image))
        {
            throw new IOException($"Could not write {pngPath}.");
        }

        File.Move(temp, pngPath, overwrite: true);
        var sidecar = SidecarWriter.GetSidecarPath(pngPath);
        var tempJson = sidecar + ".tmp";
        await using (var stream = File.Create(tempJson))
        {
            await JsonSerializer.SerializeAsync(stream, info with { Product = Path.GetFileName(pngPath) }, SidecarJson.Options, ct).ConfigureAwait(false);
        }

        File.Move(tempJson, sidecar, overwrite: true);
        return sidecar;
    }
}

/// <summary>The outcome of <see cref="MaxPixelComposite.Build"/>; owns <see cref="Image"/>.</summary>
public sealed record CompositeResult(Mat? Image, int FramesUsed, int FramesUnreadable, int FramesMismatched) : IDisposable
{
    public void Dispose() => Image?.Dispose();
}

/// <summary>The JSON sidecar saved next to a composite.</summary>
public sealed record CompositeInfo
{
    public int SchemaVersion { get; init; } = 1;

    public string Kind { get; init; } = "max-pixel composite";

    public string Product { get; init; } = string.Empty;

    public required DateTimeOffset CreatedUtc { get; init; }

    public string? SessionId { get; init; }

    public IReadOnlyList<string> SourceFolders { get; init; } = [];

    /// <summary>The time range asked for.</summary>
    public required DateTimeOffset FromUtc { get; init; }

    public required DateTimeOffset ToUtc { get; init; }

    public DateTimeOffset? FirstFrameUtc { get; init; }

    public DateTimeOffset? LastFrameUtc { get; init; }

    public string? FirstFile { get; init; }

    public string? LastFile { get; init; }

    public int FramesInRange { get; init; }

    public int FramesUsed { get; init; }

    public int FramesUnreadable { get; init; }

    public int FramesMismatched { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    /// <summary>Camera settings of the session (from its sidecar), if known.</summary>
    public CameraSettings? Camera { get; init; }

    public required SoftwareInfo Software { get; init; }
}
