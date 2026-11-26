using SkyCam.Core.Astronomy;

namespace SkyCam.Simulation.Astronomy;

/// <summary>Where the camera is. East longitudes are positive.</summary>
public sealed record SiteLocation(double LatitudeDeg = 52.5, double LongitudeDeg = -1.5);

/// <summary>
/// Low-precision positional astronomy: good to a fraction of a degree, which is plenty for a simulator.
/// The solar formulas live in <see cref="SunPosition"/> (Core), shared with the recorder's dusk/dawn schedule.
/// </summary>
public static class Astro
{
    public static double DegToRad(double deg) => SunPosition.DegToRad(deg);

    public static double RadToDeg(double rad) => SunPosition.RadToDeg(rad);

    public static double DaysSinceJ2000(DateTimeOffset utc) => SunPosition.DaysSinceJ2000(utc);

    /// <summary>Local sidereal time in degrees (0–360).</summary>
    public static double LocalSiderealTimeDeg(DateTimeOffset utc, double longitudeDeg) =>
        SunPosition.LocalSiderealTimeDeg(utc, longitudeDeg);

    /// <summary>The Sun's right ascension and declination in degrees.</summary>
    public static (double RaDeg, double DecDeg) SunEquatorial(DateTimeOffset utc) => SunPosition.Equatorial(utc);

    /// <summary>The Sun's direction in the local horizontal frame.</summary>
    public static Vec3 SunDirection(DateTimeOffset utc, SiteLocation site)
    {
        var (ra, dec) = SunEquatorial(utc);
        return EquatorialToHorizontal(ra, dec, LocalSiderealTimeDeg(utc, site.LongitudeDeg), site.LatitudeDeg);
    }

    public static double SunAltitudeDeg(DateTimeOffset utc, SiteLocation site) => SunDirection(utc, site).AltitudeDeg;

    /// <summary>Converts right ascension / declination (degrees) to a horizontal unit vector.</summary>
    public static Vec3 EquatorialToHorizontal(double raDeg, double decDeg, double lstDeg, double latitudeDeg)
    {
        var h = DegToRad(lstDeg - raDeg);
        var dec = DegToRad(decDeg);
        var lat = DegToRad(latitudeDeg);
        return EquatorialToHorizontal(Math.Cos(dec), Math.Sin(dec), Math.Cos(h), Math.Sin(h), Math.Cos(lat), Math.Sin(lat));
    }

    /// <summary>The same conversion from precomputed sines and cosines (hour angle H = LST − RA).</summary>
    public static Vec3 EquatorialToHorizontal(double cosDec, double sinDec, double cosH, double sinH, double cosLat, double sinLat) =>
        new(
            -cosDec * sinH,
            (sinDec * cosLat) - (cosDec * cosH * sinLat),
            (sinDec * sinLat) + (cosDec * cosH * cosLat));

    /// <summary>
    /// Finds when the Sun next crosses <paramref name="altitudeDeg"/> going down (<paramref name="setting"/>) or up,
    /// searching forward from <paramref name="fromUtc"/> for up to 36 hours. Returns null if it never does
    /// (e.g. midsummer at high latitude).
    /// </summary>
    public static DateTimeOffset? NextSunCrossing(DateTimeOffset fromUtc, SiteLocation site, double altitudeDeg, bool setting) =>
        SunPosition.NextCrossing(fromUtc, site.LatitudeDeg, site.LongitudeDeg, altitudeDeg, setting);

    public static double Wrap360(double deg) => SunPosition.Wrap360(deg);
}
