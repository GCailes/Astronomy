namespace SkyCam.Simulation.Astronomy;

/// <summary>
/// A 3-D vector in double precision. Directions on the sky use the local horizontal frame:
/// X = east, Y = north, Z = up (zenith).
/// </summary>
public readonly record struct Vec3(double X, double Y, double Z)
{
    public double Length => Math.Sqrt(Dot(this));

    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static Vec3 operator *(Vec3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);

    public double Dot(Vec3 b) => (X * b.X) + (Y * b.Y) + (Z * b.Z);

    public Vec3 Cross(Vec3 b) => new((Y * b.Z) - (Z * b.Y), (Z * b.X) - (X * b.Z), (X * b.Y) - (Y * b.X));

    public Vec3 Normalized()
    {
        var length = Length;
        return length > 0 ? this * (1 / length) : this;
    }

    /// <summary>The angle between two unit vectors, in radians.</summary>
    public double AngleTo(Vec3 b) => Math.Atan2(Cross(b).Length, Dot(b));

    /// <summary>A unit vector from altitude and azimuth (azimuth from north through east), in degrees.</summary>
    public static Vec3 FromAltAz(double altitudeDeg, double azimuthDeg)
    {
        var alt = Astro.DegToRad(altitudeDeg);
        var az = Astro.DegToRad(azimuthDeg);
        return new Vec3(Math.Cos(alt) * Math.Sin(az), Math.Cos(alt) * Math.Cos(az), Math.Sin(alt));
    }

    /// <summary>Altitude in degrees (for a unit vector).</summary>
    public double AltitudeDeg => Astro.RadToDeg(Math.Asin(Math.Clamp(Z, -1, 1)));

    /// <summary>Azimuth in degrees from north through east, 0–360.</summary>
    public double AzimuthDeg
    {
        get
        {
            var az = Astro.RadToDeg(Math.Atan2(X, Y));
            return az < 0 ? az + 360 : az;
        }
    }

    /// <summary>
    /// The point reached by moving <paramref name="angleRad"/> along the great circle that leaves this (unit)
    /// point in the (unit, perpendicular) direction <paramref name="tangent"/>.
    /// </summary>
    public Vec3 Along(Vec3 tangent, double angleRad) => (this * Math.Cos(angleRad)) + (tangent * Math.Sin(angleRad));

    /// <summary>The unit tangent at this (unit) point pointing along the great circle towards <paramref name="target"/>.</summary>
    public Vec3 TangentTowards(Vec3 target) => (target - (this * Dot(target))).Normalized();
}
