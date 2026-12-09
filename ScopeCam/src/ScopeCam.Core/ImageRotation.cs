namespace ScopeCam.Core;

/// <summary>
/// Turning a camera's picture on screen (display only: recordings are never rotated). Angles are in degrees,
/// clockwise as seen on screen.
/// </summary>
/// <remarks>
/// The rotated picture is treated as a new, larger picture: the rotated image inside its upright bounding box (the
/// same size, with width and height swapped, at 90° and 270°). Zoom, pan and fit then work on that box exactly as
/// on an unrotated picture (see <see cref="ViewTransform"/>), and the corners outside the image are black.
/// </remarks>
public static class ImageRotation
{
    /// <summary>The same angle in (−180, 180]; 0 for anything not finite.</summary>
    public static double Normalize(double degrees)
    {
        if (!double.IsFinite(degrees))
        {
            return 0;
        }

        var d = degrees % 360;
        if (d > 180)
        {
            d -= 360;
        }
        else if (d <= -180)
        {
            d += 360;
        }

        return Math.Abs(d) < 1e-9 ? 0 : d;
    }

    /// <summary>The size of the upright box that holds the rotated picture.</summary>
    public static (double Width, double Height) RotatedSize(double width, double height, double degrees)
    {
        var (cos, sin) = CosSin(degrees);
        return ((width * Math.Abs(cos)) + (height * Math.Abs(sin)), (width * Math.Abs(sin)) + (height * Math.Abs(cos)));
    }

    /// <summary>A point of the picture (<paramref name="x"/>, <paramref name="y"/>) in the rotated box.</summary>
    public static (double X, double Y) ToRotated(double x, double y, double width, double height, double degrees)
    {
        var (cos, sin) = CosSin(degrees);
        var (rw, rh) = RotatedSize(width, height, degrees);
        var dx = x - (width / 2);
        var dy = y - (height / 2);
        return ((dx * cos) - (dy * sin) + (rw / 2), (dx * sin) + (dy * cos) + (rh / 2));
    }

    /// <summary>A point of the rotated box back in the picture.</summary>
    public static (double X, double Y) FromRotated(double x, double y, double width, double height, double degrees)
    {
        var (cos, sin) = CosSin(degrees);
        var (rw, rh) = RotatedSize(width, height, degrees);
        var dx = x - (rw / 2);
        var dy = y - (rh / 2);
        return ((dx * cos) + (dy * sin) + (width / 2), (-dx * sin) + (dy * cos) + (height / 2));
    }

    /// <summary>Cos and sin, exact at multiples of 90° (so a quarter turn swaps width and height exactly).</summary>
    public static (double Cos, double Sin) CosSin(double degrees)
    {
        var radians = Normalize(degrees) * Math.PI / 180;
        return (Math.Round(Math.Cos(radians), 12), Math.Round(Math.Sin(radians), 12));
    }

    /// <summary>E.g. <c>90°</c>, <c>-12.5°</c>; empty when not rotated.</summary>
    public static string Describe(double degrees)
    {
        var d = Normalize(degrees);
        return d == 0 ? string.Empty : d.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "°";
    }
}
