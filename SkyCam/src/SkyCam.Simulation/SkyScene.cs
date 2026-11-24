using OpenCvSharp;
using SkyCam.Core;
using SkyCam.Simulation.GroundTruth;
using SkyCam.Simulation.Objects;
using SkyCam.Simulation.Rendering;

namespace SkyCam.Simulation;

/// <summary>
/// The scene engine: renders the sky, stars and injected objects through the fisheye and the sensor model, and
/// keeps the ground-truth log of every object added.
/// </summary>
/// <remarks>
/// <para>
/// Rendering works in electrons: sky + stars + objects → vignetting and image-circle mask → dark current and hot
/// pixels → shot and read noise → conversion gain and black level → 8-bit BGR → optional JPEG.
/// </para>
/// <para>
/// Everything random is seeded from <see cref="SceneOptions.Seed"/>; per-frame noise uses the frame's sequence
/// number, so the same seed and the same sequence of calls give identical frames.
/// </para>
/// <para>
/// <see cref="Render"/> is meant for one thread at a time. <see cref="Add"/> and the option setters may be called
/// from any thread.
/// </para>
/// </remarks>
public sealed class SkyScene : IDisposable
{
    private readonly Lock _lock = new();
    private readonly List<SimObject> _objects = [];
    private readonly List<GroundTruthRecord> _groundTruth = [];
    private readonly Dictionary<(int Width, int Height), FisheyeProjection> _projections = [];
    private readonly StarField _stars;
    private SkyBackground? _background;
    private SceneOptions _options;
    private int _nextId;

    public SkyScene(SceneOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _stars = new StarField(options.Stars, new SimRandom(options.Seed).Derive(1));
    }

    /// <summary>Raised (on the thread that called <see cref="Add"/>) for each object added.</summary>
    public event EventHandler<GroundTruthRecord>? GroundTruthAdded;

    /// <summary>
    /// Current options. Sky and sensor options can be changed while running (e.g. from sliders); the star field
    /// stays the one built from the initial options.
    /// </summary>
    public SceneOptions Options
    {
        get => _options;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            lock (_lock)
            {
                _options = value;
            }
        }
    }

    public StarField Stars => _stars;

    /// <summary>
    /// A further multiplier on the sky background set by scene drivers (a scenario's sky-brightness timeline), on top
    /// of <see cref="SkyOptions.BrightnessMultiplier"/> (the manual setting).
    /// </summary>
    public double SkyBrightnessFactor { get; set; } = 1.0;

    /// <summary>Every object added so far, in order.</summary>
    public IReadOnlyList<GroundTruthRecord> GroundTruth
    {
        get
        {
            lock (_lock)
            {
                return [.. _groundTruth];
            }
        }
    }

    /// <summary>Objects that are still (or not yet) visible.</summary>
    public int ActiveObjectCount
    {
        get
        {
            lock (_lock)
            {
                return _objects.Count;
            }
        }
    }

    /// <summary>The projection used for an image size.</summary>
    public FisheyeProjection GetProjection(int width, int height)
    {
        lock (_lock)
        {
            if (!_projections.TryGetValue((width, height), out var projection) || projection.Optics != _options.Optics)
            {
                projection = new FisheyeProjection(width, height, _options.Optics);
                _projections[(width, height)] = projection;
            }

            return projection;
        }
    }

    /// <summary>
    /// Adds an object, assigns its id and logs its ground truth (with the track for the given image size).
    /// </summary>
    public GroundTruthRecord Add(SimObject obj, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(obj);
        var projection = GetProjection(width, height);
        GroundTruthRecord record;
        lock (_lock)
        {
            obj.Id = $"{obj.Type}-{++_nextId:D5}";
            record = obj.ToGroundTruth(projection);
            _objects.Add(obj);
            _groundTruth.Add(record);
        }

        GroundTruthAdded?.Invoke(this, record);
        return record;
    }

    /// <summary>Electrons per second per pixel from the sky at the zenith (dark sky plus twilight).</summary>
    public double ZenithSkyElectronsPerSecond(DateTimeOffset utc, int width, int height)
    {
        var options = _options;
        var (dark, twilight) = SkyBackground.ZenithElectronsPerSecond(GetProjection(width, height), EffectiveSky(options), options.Sensor, utc, options.Site);
        return dark + twilight;
    }

    /// <summary>
    /// Renders one frame whose exposure starts at <paramref name="exposureStartUtc"/>. The frame's timestamp is the
    /// exposure start. The caller owns the returned frame.
    /// </summary>
    public Frame Render(DateTimeOffset exposureStartUtc, CaptureParameters capture, long sequence, CameraSettings settings)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(settings);
        using var signal = RenderSignal(exposureStartUtc, capture, sequence);
        var image = ToImage(signal, capture, sequence, out var encoded);
        return new Frame(image, exposureStartUtc, sequence, settings, encoded);
    }

    /// <summary>The noise-free signal in electrons (CV_32FC3), before dark current and noise. For tests and tools.</summary>
    public Mat RenderSignal(DateTimeOffset exposureStartUtc, CaptureParameters capture, long sequence)
    {
        ArgumentNullException.ThrowIfNull(capture);
        var options = _options;
        var exposure = Math.Max(1e-6, capture.ExposureSeconds);
        var background = GetBackground(capture.Width, capture.Height);
        var projection = background.Projection;
        var frameRandom = new SimRandom(SimRandom.Mix(options.Seed, (ulong)sequence)).Derive(2);

        var signal = new Mat(capture.Height, capture.Width, MatType.CV_32FC3);
        try
        {
            background.Render(signal, exposureStartUtc, options.Site, exposure, EffectiveSky(options), options.Sensor);
            var ctx = new RenderContext(signal, projection, options.Sensor.ZeroPointElectronsPerSecond, options.Stars.Extinction);
            _stars.Render(ctx, exposureStartUtc + TimeSpan.FromSeconds(exposure / 2), options.Site, exposure, frameRandom);

            var exposureEnd = exposureStartUtc + TimeSpan.FromSeconds(exposure);
            foreach (var obj in TakeVisibleObjects(exposureStartUtc, exposureEnd))
            {
                obj.Render(ctx, exposureStartUtc, exposure);
            }

            background.ApplyVignette(signal);
            return signal;
        }
        catch
        {
            signal.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _background?.Dispose();
            _background = null;
        }
    }

    private Mat ToImage(Mat signal, CaptureParameters capture, long sequence, out ReadOnlyMemory<byte>? encoded)
    {
        var sensor = _options.Sensor;
        var background = GetBackground(capture.Width, capture.Height);
        var exposure = Math.Max(1e-6, capture.ExposureSeconds);

        // Dark current and hot pixels (not vignetted).
        Cv2.ScaleAdd(background.Dark3, exposure, signal, signal);

        // Shot noise (σ² = signal) and read noise, as one Gaussian per pixel.
        using (var sigma = new Mat())
        using (var noise = new Mat(signal.Size(), MatType.CV_32FC3))
        {
            Cv2.Max(signal, Scalar.All(0), sigma);
            Cv2.Add(sigma, Scalar.All(sensor.ReadNoiseElectrons * sensor.ReadNoiseElectrons), sigma);
            Cv2.Sqrt(sigma, sigma);
            var rng = new RNG(SimRandom.Mix(_options.Seed, (ulong)sequence ^ 0x5EED));
            rng.Fill(noise, DistributionType.Normal, Scalar.All(0), Scalar.All(1));
            Cv2.Multiply(noise, sigma, noise, Math.Max(0, sensor.NoiseMultiplier));
            Cv2.Add(signal, noise, signal);
        }

        var image = new Mat();
        signal.ConvertTo(image, MatType.CV_8UC3, capture.DnPerElectron, sensor.BlackLevelDn);

        encoded = null;
        if (capture.JpegQuality is > 0 and <= 100)
        {
            Cv2.ImEncode(".jpg", image, out var bytes, [new ImageEncodingParam(ImwriteFlags.JpegQuality, capture.JpegQuality)]);
            image.Dispose();
            image = Cv2.ImDecode(bytes, ImreadModes.Color);
            encoded = bytes;
        }

        return image;
    }

    private SkyOptions EffectiveSky(SceneOptions options) =>
        SkyBrightnessFactor == 1.0 ? options.Sky : options.Sky with { BrightnessMultiplier = options.Sky.BrightnessMultiplier * SkyBrightnessFactor };

    private List<SimObject> TakeVisibleObjects(DateTimeOffset from, DateTimeOffset to)
    {
        lock (_lock)
        {
            _objects.RemoveAll(o => o.VisibleUntilUtc < from);
            return _objects.Where(o => o.StartUtc < to).ToList();
        }
    }

    private SkyBackground GetBackground(int width, int height)
    {
        var projection = GetProjection(width, height);
        lock (_lock)
        {
            var options = _options;
            if (_background is null || !_background.Key.Equals(SkyBackground.KeyFor(projection, options.Sky, options.Sensor)))
            {
                _background?.Dispose();
                _background = new SkyBackground(projection, options.Sky, options.Sensor, new SimRandom(options.Seed).Derive(3));
            }

            return _background;
        }
    }
}
