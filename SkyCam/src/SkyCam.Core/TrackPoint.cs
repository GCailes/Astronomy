namespace SkyCam.Core;

/// <summary>A position in image pixels at a moment in time, e.g. one point of a meteor's track.</summary>
/// <param name="TimeUtc">When the object was at this position.</param>
/// <param name="X">Column, in pixels from the left edge (sub-pixel).</param>
/// <param name="Y">Row, in pixels from the top edge (sub-pixel).</param>
public readonly record struct TrackPoint(DateTimeOffset TimeUtc, double X, double Y);
