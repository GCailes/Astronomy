namespace SkyCam.Core.Astronomy;

/// <summary>
/// Low-precision solar position (good to a fraction of a degree), used for dusk/dawn scheduling. UI-free; the
/// simulator's sky model uses the same formulas.
/// </summary>
public static class SunPosition
{
    private static readonly DateTimeOffset J2000 = new(2000, 1, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Sun altitude for nautical twilight: the Sun 12° below the horizon.</summary>
    public const double NauticalTwilightDeg = -12;

    public static double DaysSinceJ2000(DateTimeOffset utc) => (utc - J2000).TotalDays;

    /// <summary>Local sidereal time in degrees (0–360). East longitudes are positive.</summary>
    public static double LocalSiderealTimeDeg(DateTimeOffset utc, double longitudeDeg)
    {
        var gmst = 280.46061837 + (360.98564736629 * DaysSinceJ2000(utc));
        return Wrap360(gmst + longitudeDeg);
    }

    /// <summary>The Sun's right ascension and declination in degrees.</summary>
    public static (double RaDeg, double DecDeg) Equatorial(DateTimeOffset utc)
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

    /// <summary>The Sun's altitude above the horizon in degrees, for a site at the given latitude and longitude.</summary>
    public static double AltitudeDeg(DateTimeOffset utc, double latitudeDeg, double longitudeDeg)
    {
        var (ra, dec) = Equatorial(utc);
        var h = DegToRad(LocalSiderealTimeDeg(utc, longitudeDeg) - ra);
        var d = DegToRad(dec);
        var lat = DegToRad(latitudeDeg);
        var sinAlt = (Math.Sin(d) * Math.Sin(lat)) + (Math.Cos(d) * Math.Cos(h) * Math.Cos(lat));
        return RadToDeg(Math.Asin(Math.Clamp(sinAlt, -1, 1)));
    }

    /// <summary>
    /// Finds when the Sun next crosses <paramref name="altitudeDeg"/> going down (<paramref name="setting"/>) or up,
    /// searching forward from <paramref name="fromUtc"/> for up to 36 hours. Returns null if it never does
    /// (e.g. midsummer at high latitude).
    /// </summary>
    public static DateTimeOffset? NextCrossing(
        DateTimeOffset fromUtc, double latitudeDeg, double longitudeDeg, double altitudeDeg, bool setting)
    {
        double Value(DateTimeOffset t) => AltitudeDeg(t, latitudeDeg, longitudeDeg) - altitudeDeg;

        var step = TimeSpan.FromMinutes(5);
        var t = fromUtc;
        var previous = Value(t);
        for (var i = 0; i < 36 * 12; i++)
        {
            var next = t + step;
            var value = Value(next);
            if (setting ? previous > 0 && value <= 0 : previous < 0 && value >= 0)
            {
                // Bisect to about a second.
                var lo = t;
                var hi = next;
                while (hi - lo > TimeSpan.FromSeconds(1))
                {
                    var mid = lo + ((hi - lo) / 2);
                    if ((Value(mid) > 0) == (previous > 0))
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

    public static double DegToRad(double deg) => deg * Math.PI / 180.0;

    public static double RadToDeg(double rad) => rad * 180.0 / Math.PI;

    public static double Wrap360(double deg)
    {
        var r = deg % 360.0;
        return r < 0 ? r + 360.0 : r;
    }
}
