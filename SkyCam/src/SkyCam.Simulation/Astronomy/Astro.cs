namespace SkyCam.Simulation.Astronomy;

/// <summary>Where the camera is. East longitudes are positive.</summary>
public sealed record SiteLocation(double LatitudeDeg = 52.5, double LongitudeDeg = -1.5);

/// <summary>Low-precision positional astronomy: good to a fraction of a degree, which is plenty for a simulator.</summary>
public static class Astro
{
    private static readonly DateTimeOffset J2000 = new(2000, 1, 1, 12, 0, 0, TimeSpan.Zero);

    public static double DegToRad(double deg) => deg * Math.PI / 180.0;

    public static double RadToDeg(double rad) => rad * 180.0 / Math.PI;

    public static double DaysSinceJ2000(DateTimeOffset utc) => (utc - J2000).TotalDays;

    /// <summary>Local sidereal time in degrees (0–360).</summary>
    public static double LocalSiderealTimeDeg(DateTimeOffset utc, double longitudeDeg)
    {
        var gmst = 280.46061837 + (360.98564736629 * DaysSinceJ2000(utc));
        return Wrap360(gmst + longitudeDeg);
    }

    /// <summary>The Sun's right ascension and declination in degrees.</summary>
    public static (double RaDeg, double DecDeg) SunEquatorial(DateTimeOffset utc)
    {
        var n = DaysSinceJ2000(utc);
        var l = Wrap360(280.460 + (0.9856474 * n));
        var g = DegToRad(Wrap360(357.528 + (0.9856003 * n)));
        var lambda = DegToRad(l + (1.915 * Math.Sin(g)) + (0.020 * Math.Sin(2 * g)));
        var epsilon = DegToRad(23.439 - (0.0000004 * n));
        var ra = RadToDeg(Math.Atan2(Math.Cos(epsilon) * Math.Sin(lambda), Math.Cos(lambda)));
        var dec = RadToDeg(Math.Asin(Math.Sin(epsilon) * Math.Sin(lambda)));
        return (Wrap360(ra), dec);
    }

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
    public static DateTimeOffset? NextSunCrossing(DateTimeOffset fromUtc, SiteLocation site, double altitudeDeg, bool setting)
    {
        var step = TimeSpan.FromMinutes(5);
        var t = fromUtc;
        var previous = SunAltitudeDeg(t, site) - altitudeDeg;
        for (var i = 0; i < 36 * 12; i++)
        {
            var next = t + step;
            var value = SunAltitudeDeg(next, site) - altitudeDeg;
            if (setting ? previous > 0 && value <= 0 : previous < 0 && value >= 0)
            {
                // Bisect to about a second.
                var lo = t;
                var hi = next;
                while (hi - lo > TimeSpan.FromSeconds(1))
                {
                    var mid = lo + ((hi - lo) / 2);
                    var midValue = SunAltitudeDeg(mid, site) - altitudeDeg;
                    if ((midValue > 0) == (previous > 0))
                    {
                        lo = mid;
                    }
                    else
                    {
                        hi = mid;
                    }
                }

                return hi;
            }

            previous = value;
            t = next;
        }

        return null;
    }

    public static double Wrap360(double deg)
    {
        var r = deg % 360.0;
        return r < 0 ? r + 360.0 : r;
    }
}
