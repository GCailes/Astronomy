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

    /// <summary>Image size the track refers to.</summary>
    public int ImageWidth { get; init; }

    public int ImageHeight { get; init; }
}
