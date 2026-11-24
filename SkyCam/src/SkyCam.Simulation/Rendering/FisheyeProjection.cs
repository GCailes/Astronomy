using SkyCam.Simulation.Astronomy;

namespace SkyCam.Simulation.Rendering;

/// <summary>Lens and mounting: an equidistant fisheye looking straight up.</summary>
public sealed record OpticsOptions
{
    /// <summary>Full field of view across the image circle, in degrees (the current lens: 170°).</summary>
    public double FieldOfViewDeg { get; init; } = 170;

    /// <summary>Image circle radius as a fraction of half the image height (1 = touches top and bottom).</summary>
    public double CircleRadiusFraction { get; init; } = 0.98;

    /// <summary>Image circle centre offset from the image centre, as a fraction of the image height.</summary>
    public double CentreOffsetX { get; init; }

    public double CentreOffsetY { get; init; }

    /// <summary>Rotation of north from "up" in the image, degrees (positive = anticlockwise on the image).</summary>
    public double RotationDeg { get; init; }

    /// <summary>
    /// Brightness lost at the edge of the image circle through vignetting, 0–1 (0.4 = the edge gets 60 % of the
    /// centre's light). Falls off smoothly as a power of the radius.
    /// </summary>
    public double Vignetting { get; init; } = 0.4;

    /// <summary>Star image (PSF) Gaussian sigma in pixels at 1920 pixels wide; scaled with resolution.</summary>
    public double PsfSigmaAt1080p { get; init; } = 0.85;
}

/// <summary>
/// Maps sky directions to pixels and back through an equidistant fisheye (r = f·θ, θ = zenith angle).
/// North is at the top and east on the left, as seen looking up at the sky.
/// </summary>
public sealed class FisheyeProjection
{
    private readonly double _cosRot;
    private readonly double _sinRot;

    public FisheyeProjection(int width, int height, OpticsOptions optics)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 16);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 16);
        ArgumentNullException.ThrowIfNull(optics);
        Width = width;
        Height = height;
        Optics = optics;
        CentreX = (width / 2.0) + (optics.CentreOffsetX * height);
        CentreY = (height / 2.0) + (optics.CentreOffsetY * height);
        CircleRadius = optics.CircleRadiusFraction * height / 2.0;
        MaxZenithAngleRad = Astro.DegToRad(optics.FieldOfViewDeg / 2.0);
        PixelsPerRadian = CircleRadius / MaxZenithAngleRad;
        PsfSigma = Math.Max(0.5, optics.PsfSigmaAt1080p * width / 1920.0);
        var rot = Astro.DegToRad(optics.RotationDeg);
        _cosRot = Math.Cos(rot);
        _sinRot = Math.Sin(rot);
    }

    public int Width { get; }

    public int Height { get; }

    public OpticsOptions Optics { get; }

    public double CentreX { get; }

    public double CentreY { get; }

    /// <summary>Radius of the image circle in pixels.</summary>
    public double CircleRadius { get; }

    public double MaxZenithAngleRad { get; }

    /// <summary>The lens focal length in pixels: pixels per radian of zenith angle.</summary>
    public double PixelsPerRadian { get; }

    public double PixelsPerDegree => PixelsPerRadian * Math.PI / 180.0;

    /// <summary>Gaussian sigma of a point source, in pixels.</summary>
    public double PsfSigma { get; }

    /// <summary>Lowest altitude inside the image circle, in degrees.</summary>
    public double MinAltitudeDeg => 90.0 - Astro.RadToDeg(MaxZenithAngleRad);

    /// <summary>Projects a unit direction. Returns false when it falls outside the image circle.</summary>
    public bool TryProject(Vec3 direction, out double x, out double y)
    {
        var theta = Math.Acos(Math.Clamp(direction.Z, -1, 1));
        var r = theta * PixelsPerRadian;
        var h = Math.Sqrt((direction.X * direction.X) + (direction.Y * direction.Y));
        double ex = 0, ny = 0;
        if (h > 1e-12)
        {
            ex = direction.X / h;
            ny = direction.Y / h;
        }

        // Rotate (east, north) then map east → left, north → up.
        var e = (ex * _cosRot) - (ny * _sinRot);
        var n = (ex * _sinRot) + (ny * _cosRot);
        x = CentreX - (r * e);
        y = CentreY - (r * n);
        return theta <= MaxZenithAngleRad;
    }

    /// <summary>The sky direction seen at a pixel (also defined outside the image circle).</summary>
    public Vec3 Unproject(double x, double y)
    {
        var e = (CentreX - x) / PixelsPerRadian;
        var n = (CentreY - y) / PixelsPerRadian;
        var theta = Math.Sqrt((e * e) + (n * n));
        if (theta < 1e-12)
        {
            return new Vec3(0, 0, 1);
        }

        // Undo the rotation.
        var ex = (e * _cosRot) + (n * _sinRot);
        var ny = (-e * _sinRot) + (n * _cosRot);
        var s = Math.Sin(theta) / theta;
        return new Vec3(ex * s, ny * s, Math.Cos(theta));
    }

    /// <summary>True if the pixel is inside the image circle.</summary>
    public bool IsInsideCircle(double x, double y)
    {
        var dx = x - CentreX;
        var dy = y - CentreY;
        return (dx * dx) + (dy * dy) <= CircleRadius * CircleRadius;
    }
}
