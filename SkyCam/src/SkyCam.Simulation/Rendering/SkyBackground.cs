using OpenCvSharp;
using SkyCam.Simulation.Astronomy;

namespace SkyCam.Simulation.Rendering;

/// <summary>
/// Per-pixel maps for one image size: the shape of the sky background (light-pollution dome, airglow
/// brightening towards the horizon, pixel solid angle), the twilight glow towards the Sun, vignetting with the
/// image-circle mask, and the sensor's dark current with hot pixels.
/// </summary>
internal sealed unsafe class SkyBackground : IDisposable
{
    private const double ArcsecPerRadian = 206264.806;

    // Twilight sky brightness at the zenith (mag/arcsec²) against the Sun's altitude (degrees).
    private static readonly (double SunAlt, double Mag)[] TwilightTable =
    [
        (-18.5, 99), (-18, 23.5), (-15, 20.6), (-12, 17.8), (-9, 14.6), (-6, 11.4), (-3, 8.5), (0, 5.8), (10, 3.0),
    ];

    private static readonly Bgr LightPollutionColour = new Bgr(0.70, 0.95, 1.20).Normalized();
    private static readonly Bgr TwilightColour = new Bgr(1.25, 1.0, 0.75).Normalized();

    private readonly Mat _base3;
    private readonly Mat _vignette3;
    private Mat? _twilight3;
    private double _twilightAzimuth = double.NaN;

    public SkyBackground(FisheyeProjection projection, SkyOptions sky, SensorOptions sensor, SimRandom random)
    {
        Projection = projection;
        Key = KeyFor(projection, sky, sensor);
        PixelArcsec2 = PixelArea(projection);
        _base3 = BuildBase(projection, sky);
        _vignette3 = BuildVignette(projection);
        Dark3 = BuildDark(projection.Width, projection.Height, sensor, random);
    }

    public FisheyeProjection Projection { get; }

    /// <summary>The settings the maps were built from; a change means a rebuild.</summary>
    public object Key { get; }

    /// <summary>Sky area seen by one pixel at the image centre, in square arcseconds.</summary>
    public double PixelArcsec2 { get; }

    /// <summary>Dark current per pixel and channel, electrons per second (hot pixels included).</summary>
    public Mat Dark3 { get; }

    /// <summary>Zenith sky brightness of twilight alone, mag/arcsec², or +∞ when the Sun is too low to matter.</summary>
    public static double TwilightMagnitude(double sunAltitudeDeg)
    {
        if (sunAltitudeDeg <= TwilightTable[0].SunAlt)
        {
            return double.PositiveInfinity;
        }

        if (sunAltitudeDeg >= TwilightTable[^1].SunAlt)
        {
            return TwilightTable[^1].Mag;
        }

        for (var i = 1; i < TwilightTable.Length; i++)
        {
            if (sunAltitudeDeg <= TwilightTable[i].SunAlt)
            {
                var (a0, m0) = TwilightTable[i - 1];
                var (a1, m1) = TwilightTable[i];
                if (i == 1)
                {
                    return double.PositiveInfinity;
                }

                return m0 + ((m1 - m0) * (sunAltitudeDeg - a0) / (a1 - a0));
            }
        }

        return double.PositiveInfinity;
    }

    /// <summary>Electrons per second per pixel at the zenith from the dark sky and from twilight.</summary>
    public static (double Dark, double Twilight) ZenithElectronsPerSecond(FisheyeProjection projection, SkyOptions sky, SensorOptions sensor, DateTimeOffset utc, SiteLocation site)
    {
        var zp = sensor.ZeroPointElectronsPerSecond * PixelArea(projection) * sky.BrightnessMultiplier;
        var dark = zp * RenderContext.FluxFromMagnitude(sky.ZenithMagnitude);
        var twilight = 0.0;
        if (sky.Twilight)
        {
            var mag = TwilightMagnitude(Astro.SunAltitudeDeg(utc, site));
            twilight = double.IsFinite(mag) ? zp * RenderContext.FluxFromMagnitude(mag) : 0;
        }

        return (dark, twilight);
    }

    /// <summary>Writes the sky background for one exposure into <paramref name="signal"/> (overwrites it).</summary>
    public void Render(Mat signal, DateTimeOffset utc, SiteLocation site, double exposureSeconds, SkyOptions sky, SensorOptions sensor)
    {
        var (dark, twilight) = ZenithElectronsPerSecond(Projection, sky, sensor, utc, site);
        var d = dark * exposureSeconds;
        Cv2.Multiply(_base3, new Scalar(d * LightPollutionColour.B, d * LightPollutionColour.G, d * LightPollutionColour.R), signal);

        if (twilight > 0)
        {
            var sunAz = Astro.SunDirection(utc, site).AzimuthDeg;
            if (_twilight3 is null || Math.Abs(DeltaAzimuth(sunAz, _twilightAzimuth)) > 3)
            {
                _twilight3?.Dispose();
                _twilight3 = BuildTwilight(Projection, sunAz);
                _twilightAzimuth = sunAz;
            }

            var t = twilight * exposureSeconds;
            using var tw = new Mat();
            Cv2.Multiply(_twilight3, new Scalar(t * TwilightColour.B, t * TwilightColour.G, t * TwilightColour.R), tw);
            Cv2.Add(signal, tw, signal);
        }
    }

    /// <summary>Applies vignetting and blacks out everything outside the image circle.</summary>
    public void ApplyVignette(Mat signal) => Cv2.Multiply(signal, _vignette3, signal);

    public void Dispose()
    {
        _base3.Dispose();
        _vignette3.Dispose();
        _twilight3?.Dispose();
        Dark3.Dispose();
    }

    /// <summary>Identifies what the maps depend on: geometry, light-pollution shape, dark current and hot pixels.</summary>
    public static object KeyFor(FisheyeProjection projection, SkyOptions sky, SensorOptions sensor) =>
        (projection, sky.HorizonGlow, sky.GlowAzimuthDeg, sensor.DarkCurrentElectronsPerSecond, sensor.HotPixelFraction, sensor.HotPixelElectronsPerSecond);

    private static double PixelArea(FisheyeProjection projection) => Math.Pow(ArcsecPerRadian / projection.PixelsPerRadian, 2);

    private static double DeltaAzimuth(double a, double b)
    {
        if (double.IsNaN(b))
        {
            return 180;
        }

        var d = Astro.Wrap360(a - b);
        return d > 180 ? d - 360 : d;
    }

    /// <summary>Sky area per pixel relative to the centre: sin θ / θ for an equidistant fisheye.</summary>
    private static double SolidAngleFactor(Vec3 v)
    {
        var theta = Math.Acos(Math.Clamp(v.Z, -1, 1));
        return theta < 1e-6 ? 1 : Math.Sin(theta) / theta;
    }

    /// <summary>Van Rhijn brightening of airglow and scattered light towards the horizon (1 at the zenith).</summary>
    private static double VanRhijn(Vec3 v)
    {
        var sin2 = 1 - (v.Z * v.Z);
        return 1 / Math.Sqrt(1 - (0.92 * sin2));
    }

    private static Mat BuildBase(FisheyeProjection p, SkyOptions sky)
    {
        var glowAz = Astro.DegToRad(sky.GlowAzimuthDeg);
        var glowDir = (Math.Sin(glowAz), Math.Cos(glowAz));
        return BuildMap(p, v =>
        {
            var alt = Math.Max(0, v.AltitudeDeg);
            var h = Math.Sqrt((v.X * v.X) + (v.Y * v.Y));
            var cosDaz = h > 1e-9 ? ((v.X * glowDir.Item1) + (v.Y * glowDir.Item2)) / h : 0;
            var towards = Math.Max(0, cosDaz);
            var glow = sky.HorizonGlow * Math.Exp(-alt / 12.0) * (0.25 + (0.75 * towards * towards));
            return VanRhijn(v) * (1 + glow) * SolidAngleFactor(v);
        });
    }

    private static Mat BuildTwilight(FisheyeProjection p, double sunAzimuthDeg)
    {
        var sunAz = Astro.DegToRad(sunAzimuthDeg);
        var sunDir = (Math.Sin(sunAz), Math.Cos(sunAz));
        return BuildMap(p, v =>
        {
            var alt = Math.Max(0, v.AltitudeDeg);
            var h = Math.Sqrt((v.X * v.X) + (v.Y * v.Y));
            var cosDaz = h > 1e-9 ? ((v.X * sunDir.Item1) + (v.Y * sunDir.Item2)) / h : 0;
            var towards = Math.Max(0, cosDaz);
            return (1 + (2.5 * Math.Exp(-alt / 15.0) * towards * towards) + (0.5 * Math.Exp(-alt / 25.0))) * SolidAngleFactor(v);
        });
    }

    private static Mat BuildVignette(FisheyeProjection p)
    {
        var r0 = p.CircleRadius;
        var strength = Math.Clamp(p.Optics.Vignetting, 0, 1);
        var map = new Mat(p.Height, p.Width, MatType.CV_32FC3);
        var data = (float*)map.DataPointer;
        for (var y = 0; y < p.Height; y++)
        {
            var row = data + ((long)y * p.Width * 3);
            for (var x = 0; x < p.Width; x++)
            {
                var dx = x - p.CentreX;
                var dy = y - p.CentreY;
                var r = Math.Sqrt((dx * dx) + (dy * dy));
                var edge = Math.Clamp(r0 + 0.5 - r, 0, 1);
                var value = (float)(edge * (1 - (strength * Math.Pow(Math.Min(r / r0, 1), 2.5))));
                row[(x * 3) + 0] = value;
                row[(x * 3) + 1] = value;
                row[(x * 3) + 2] = value;
            }
        }

        return map;
    }

    private static Mat BuildDark(int width, int height, SensorOptions sensor, SimRandom random)
    {
        var map = new Mat(height, width, MatType.CV_32FC3, Scalar.All(sensor.DarkCurrentElectronsPerSecond));
        var data = (float*)map.DataPointer;
        var hot = (long)Math.Round((long)width * height * Math.Clamp(sensor.HotPixelFraction, 0, 0.1));
        for (long i = 0; i < hot; i++)
        {
            var x = random.Next(0, width);
            var y = random.Next(0, height);
            var rate = (float)random.NextExponential(sensor.HotPixelElectronsPerSecond);

            // Most hot pixels show in one colour channel after demosaicing; some are white.
            var channel = random.Next(0, 4);
            var p = data + ((((long)y * width) + x) * 3);
            for (var c = 0; c < 3; c++)
            {
                if (channel == 3 || channel == c)
                {
                    p[c] += rate;
                }
            }
        }

        return map;
    }

    private static Mat BuildMap(FisheyeProjection p, Func<Vec3, double> shape)
    {
        var map = new Mat(p.Height, p.Width, MatType.CV_32FC3);
        var data = (float*)map.DataPointer;
        for (var y = 0; y < p.Height; y++)
        {
            var row = data + ((long)y * p.Width * 3);
            for (var x = 0; x < p.Width; x++)
            {
                var value = (float)shape(p.Unproject(x, y));
                row[(x * 3) + 0] = value;
                row[(x * 3) + 1] = value;
                row[(x * 3) + 2] = value;
            }
        }

        return map;
    }
}
