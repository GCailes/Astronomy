using OpenCvSharp;
using SkyCam.Simulation.Astronomy;

namespace SkyCam.Simulation.Rendering;

/// <summary>
/// What scene objects draw into: a 3-channel float image of collected electrons, plus the projection and
/// photometry needed to turn magnitudes into electrons.
/// </summary>
public sealed unsafe class RenderContext
{
    private readonly float* _data;

    internal RenderContext(Mat signal, FisheyeProjection projection, double zeroPoint, double extinction)
    {
        if (signal.Type() != MatType.CV_32FC3 || !signal.IsContinuous())
        {
            throw new ArgumentException("The signal image must be a continuous CV_32FC3 Mat.", nameof(signal));
        }

        _data = (float*)signal.DataPointer;
        Width = signal.Width;
        Height = signal.Height;
        Projection = projection;
        ZeroPointElectronsPerSecond = zeroPoint;
        Extinction = extinction;
    }

    public int Width { get; }

    public int Height { get; }

    public FisheyeProjection Projection { get; }

    /// <summary>Electrons per second from a magnitude 0 source.</summary>
    public double ZeroPointElectronsPerSecond { get; }

    /// <summary>Extinction in magnitudes per airmass.</summary>
    public double Extinction { get; }

    /// <summary>Converts a magnitude to relative flux (magnitude 0 = 1).</summary>
    public static double FluxFromMagnitude(double magnitude) => Math.Pow(10, -0.4 * magnitude);

    public static double MagnitudeFromFlux(double flux) => flux > 0 ? -2.5 * Math.Log10(flux) : double.PositiveInfinity;

    /// <summary>Relative airmass for a direction (1 at the zenith, capped near the horizon).</summary>
    public static double Airmass(Vec3 direction) => 1.0 / Math.Max(direction.Z, 0.1);

    /// <summary>Fraction of light that gets through the atmosphere in this direction.</summary>
    public double Transmission(Vec3 direction) => Math.Pow(10, -0.4 * Extinction * (Airmass(direction) - 1));

    /// <summary>
    /// Adds a Gaussian spot holding <paramref name="electrons"/> in total (per channel, before colour weights),
    /// centred at (<paramref name="x"/>, <paramref name="y"/>).
    /// </summary>
    public void AddPoint(double x, double y, double sigma, double electrons, Bgr colour)
    {
        if (electrons <= 0 || !double.IsFinite(x) || !double.IsFinite(y))
        {
            return;
        }

        var radius = Math.Min(64, (int)Math.Ceiling(3 * sigma));
        var cx = (int)Math.Round(x);
        var cy = (int)Math.Round(y);
        if (cx + radius < 0 || cy + radius < 0 || cx - radius >= Width || cy - radius >= Height)
        {
            return;
        }

        var size = (2 * radius) + 1;
        Span<double> wx = stackalloc double[size];
        Span<double> wy = stackalloc double[size];
        var inv = 1.0 / (2 * sigma * sigma);
        double sx = 0, sy = 0;
        for (var i = 0; i < size; i++)
        {
            var dx = cx - radius + i - x;
            var dy = cy - radius + i - y;
            wx[i] = Math.Exp(-dx * dx * inv);
            wy[i] = Math.Exp(-dy * dy * inv);
            sx += wx[i];
            sy += wy[i];
        }

        var scale = electrons / (sx * sy);
        var b = (float)(scale * colour.B);
        var g = (float)(scale * colour.G);
        var r = (float)(scale * colour.R);
        for (var j = 0; j < size; j++)
        {
            var py = cy - radius + j;
            if ((uint)py >= (uint)Height)
            {
                continue;
            }

            var row = _data + ((long)py * Width * 3);
            var wyj = (float)wy[j];
            for (var i = 0; i < size; i++)
            {
                var px = cx - radius + i;
                if ((uint)px >= (uint)Width)
                {
                    continue;
                }

                var w = wyj * (float)wx[i];
                var p = row + (px * 3);
                p[0] += w * b;
                p[1] += w * g;
                p[2] += w * r;
            }
        }
    }
}
