namespace SkyCam.Simulation.Rendering;

/// <summary>A colour as relative blue/green/red weights (OpenCV channel order). White is (1, 1, 1).</summary>
public readonly record struct Bgr(double B, double G, double R)
{
    public static Bgr White { get; } = new(1, 1, 1);

    /// <summary>Scales so the mean of the three channels is 1, so the colour does not change total brightness.</summary>
    public Bgr Normalized()
    {
        var mean = (B + G + R) / 3;
        return mean > 0 ? new Bgr(B / mean, G / mean, R / mean) : White;
    }

    /// <summary>Approximate star colour from a B−V colour index (−0.3 blue-white … 2.0 deep orange).</summary>
    public static Bgr FromColourIndex(double bv)
    {
        var t = Math.Clamp((bv + 0.3) / 2.3, 0, 1);
        return new Bgr(1.25 - (0.7 * t), 1.0 - (0.1 * t), 0.75 + (0.55 * t)).Normalized();
    }
}
