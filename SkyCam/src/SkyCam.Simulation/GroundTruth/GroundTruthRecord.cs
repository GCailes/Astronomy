using SkyCam.Core;

namespace SkyCam.Simulation.GroundTruth;

/// <summary>Object types the simulator can inject.</summary>
public static class SimObjectTypes
{
    public const string Meteor = "meteor";
    public const string Fireball = "fireball";
    public const string Aircraft = "aircraft";
    public const string Satellite = "satellite";
}

/// <summary>
/// The truth about one injected object, written as one JSON line per object (plan §6.6).
/// </summary>
/// <param name="Id">Unique within a run, e.g. "meteor-0007".</param>
/// <param name="Type">One of <see cref="SimObjectTypes"/>.</param>
/// <param name="StartUtc">When the object first appears.</param>
/// <param name="EndUtc">When it disappears (a meteor's persistent train may linger slightly longer).</param>
/// <param name="PeakMagnitude">Brightest apparent magnitude (outside the atmosphere; lower is brighter).</param>
/// <param name="Track">Pixel positions over time, only where the object is inside the image circle.</param>
public sealed record GroundTruthRecord(
    string Id,
    string Type,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    double PeakMagnitude,
    IReadOnlyList<TrackPoint> Track)
{
    /// <summary>Where it came from, e.g. "sporadic", "Geminids", "manual".</summary>
    public string? Label { get; init; }

    /// <summary>Type-specific numbers: angular speed, duration, path length, start altitude…</summary>
    public IReadOnlyDictionary<string, double>? Parameters { get; init; }

    /// <summary>
    /// The image area the object covers: its whole track plus a margin for its glow, clipped to the image. Null when
    /// it never enters the image circle. A detector's "area of interest" for this object should overlap it.
    /// </summary>
    public PixelBox? Bounds { get; init; }

    /// <summary>Image size the track refers to.</summary>
    public int ImageWidth { get; init; }

    public int ImageHeight { get; init; }
}

/// <summary>A rectangle in image pixels: left, top, width and height.</summary>
public sealed record PixelBox(int X, int Y, int Width, int Height)
{
    /// <summary>The box around <paramref name="track"/>, grown by <paramref name="margin"/> and clipped to the image; null for no points.</summary>
    public static PixelBox? Around(IReadOnlyList<TrackPoint> track, double margin, int imageWidth, int imageHeight)
    {
        ArgumentNullException.ThrowIfNull(track);
        if (track.Count == 0)
        {
            return null;
        }

        var left = (int)Math.Floor(Math.Max(0, track.Min(p => p.X) - margin));
        var top = (int)Math.Floor(Math.Max(0, track.Min(p => p.Y) - margin));
        var right = (int)Math.Ceiling(Math.Min(imageWidth, track.Max(p => p.X) + margin));
        var bottom = (int)Math.Ceiling(Math.Min(imageHeight, track.Max(p => p.Y) + margin));
        return new PixelBox(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
    }

    /// <summary>True when the two boxes share at least one pixel.</summary>
    public bool Overlaps(PixelBox other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return X < other.X + other.Width && other.X < X + Width && Y < other.Y + other.Height && other.Y < Y + Height;
    }
}
