using SkyCam.Simulation.Astronomy;

namespace SkyCam.Simulation.Rendering;

/// <summary>A random but reproducible star catalogue covering the whole celestial sphere.</summary>
public sealed class StarField
{
    private const double BrightestMagnitude = -1.5;

    /// <summary>Upper limit on the relative σ of twinkling (strong scintillation saturates).</summary>
    private const double MaxScintillation = 0.6;

    private readonly double[] _cosDec;
    private readonly double[] _sinDec;
    private readonly double[] _cosRa;
    private readonly double[] _sinRa;
    private readonly double[] _flux;
    private readonly Bgr[] _colour;

    public StarField(StarFieldOptions options, SimRandom random)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(random);
        Options = options;

        // Cumulative star counts over the whole sky follow roughly N(<m) ≈ 4.5 × 10^(0.5 m):
        // ~15 stars brighter than 1st magnitude, ~4,500 to 6th, ~14,000 to 7th.
        var count = (int)Math.Clamp(4.5 * Math.Pow(10, 0.5 * options.LimitingMagnitude), 0, 200_000);
        Count = count;
        _cosDec = new double[count];
        _sinDec = new double[count];
        _cosRa = new double[count];
        _sinRa = new double[count];
        _flux = new double[count];
        _colour = new Bgr[count];
        var magnitudes = new double[count];
        Magnitudes = magnitudes;

        for (var i = 0; i < count; i++)
        {
            var ra = random.Range(0, 2 * Math.PI);
            var sinDec = random.Range(-1, 1);
            var m = Math.Max(BrightestMagnitude, options.LimitingMagnitude + (2 * Math.Log10(1 - random.NextDouble())));
            _sinDec[i] = sinDec;
            _cosDec[i] = Math.Sqrt(1 - (sinDec * sinDec));
            _cosRa[i] = Math.Cos(ra);
            _sinRa[i] = Math.Sin(ra);
            magnitudes[i] = m;
            _flux[i] = RenderContext.FluxFromMagnitude(m);
            _colour[i] = Bgr.FromColourIndex(Math.Clamp(0.6 + (0.45 * random.NextGaussian()), -0.3, 2.0));
        }
    }

    public StarFieldOptions Options { get; }

    public int Count { get; }

    public IReadOnlyList<double> Magnitudes { get; }

    /// <summary>The horizontal direction of every star at a moment.</summary>
    public IEnumerable<(int Index, Vec3 Direction)> Positions(DateTimeOffset utc, SiteLocation site)
    {
        ArgumentNullException.ThrowIfNull(site);
        var lst = Astro.DegToRad(Astro.LocalSiderealTimeDeg(utc, site.LongitudeDeg));
        var cosLst = Math.Cos(lst);
        var sinLst = Math.Sin(lst);
        var lat = Astro.DegToRad(site.LatitudeDeg);
        var cosLat = Math.Cos(lat);
        var sinLat = Math.Sin(lat);
        for (var i = 0; i < Count; i++)
        {
            // H = LST − RA
            var cosH = (cosLst * _cosRa[i]) + (sinLst * _sinRa[i]);
            var sinH = (sinLst * _cosRa[i]) - (cosLst * _sinRa[i]);
            yield return (i, Astro.EquatorialToHorizontal(_cosDec[i], _sinDec[i], cosH, sinH, cosLat, sinLat));
        }
    }

    /// <summary>Draws the stars that are inside the image circle.</summary>
    public void Render(RenderContext ctx, DateTimeOffset utc, SiteLocation site, double exposureSeconds, SimRandom random)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(random);
        var projection = ctx.Projection;
        var minZ = Math.Cos(projection.MaxZenithAngleRad);
        var sigma = projection.PsfSigma;

        // Scintillation averages down roughly as 1/√t beyond ~10 ms.
        var scintillation = Options.Scintillation * Math.Sqrt(0.01 / Math.Max(exposureSeconds, 0.01));
        var electronsPerFlux = ctx.ZeroPointElectronsPerSecond * exposureSeconds;

        foreach (var (i, direction) in Positions(utc, site))
        {
            if (direction.Z < minZ || !projection.TryProject(direction, out var x, out var y))
            {
                continue;
            }

            // Stronger towards the horizon, but saturating there; log-normal so it never goes negative and
            // averages to 1.
            var airmass = Math.Min(RenderContext.Airmass(direction), 4);
            var s = Math.Min(MaxScintillation, scintillation * Math.Pow(airmass, 1.75));
            var twinkle = Math.Exp((s * random.NextGaussian()) - (s * s / 2));
            var electrons = _flux[i] * electronsPerFlux * ctx.Transmission(direction) * twinkle;
            ctx.AddPoint(x, y, sigma, electrons, _colour[i]);
        }
    }
}
