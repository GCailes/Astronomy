using SkyCam.Core;
using SkyCam.Simulation.GroundTruth;
using SkyCam.Simulation.Objects;

namespace SkyCam.Simulation;

/// <summary>Decides how each simulated frame is captured: a fixed setting, or an emulated camera.</summary>
public interface ICaptureModel
{
    /// <summary>The capture parameters for the next frame.</summary>
    CaptureParameters Current { get; }

    /// <summary>The settings to report on frames (as a real camera reports what it applied).</summary>
    CameraSettings Settings { get; }

    /// <summary>Time from one frame's start to the next.</summary>
    TimeSpan FrameInterval { get; }

    /// <summary>Called before each frame, e.g. to run auto-exposure against the current sky.</summary>
    void BeforeFrame(SimulationEngine engine, DateTimeOffset frameStartUtc)
    {
    }
}

/// <summary>Captures every frame the same way.</summary>
public sealed class FixedCapture : ICaptureModel
{
    public FixedCapture(CaptureParameters parameters, TimeSpan? frameInterval = null)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        Current = parameters;
        FrameInterval = frameInterval ?? TimeSpan.FromSeconds(Math.Max(parameters.ExposureSeconds, 1.0 / 30));
        Settings = new CameraSettings
        {
            Width = parameters.Width,
            Height = parameters.Height,
            FramesPerSecond = 1 / FrameInterval.TotalSeconds,
            FourCC = parameters.JpegQuality > 0 ? "MJPG" : null,
            AutoExposure = false,
            Exposure = parameters.ExposureSeconds,
            Backend = "simulator",
        };
    }

    public CaptureParameters Current { get; }

    public CameraSettings Settings { get; }

    public TimeSpan FrameInterval { get; }
}

/// <summary>
/// Something that adds objects to the scene as simulated time passes (e.g. a scenario's meteor timeline).
/// </summary>
public interface ISceneDriver
{
    /// <summary>
    /// Called before each frame with the frame's time window; adds anything that starts in [from, to) and
    /// adjusts the scene (sky brightness…) for <paramref name="from"/>.
    /// </summary>
    void Advance(SimulationEngine engine, DateTimeOffset from, DateTimeOffset to);
}

/// <summary>
/// Produces a stream of simulated frames: keeps simulated time, asks the capture model how to expose each frame,
/// lets scene drivers inject objects, and renders through the <see cref="SkyScene"/>.
/// </summary>
/// <remarks>Thread-safe: frames can be rendered on one thread while objects are injected from another.</remarks>
public sealed class SimulationEngine : IDisposable
{
    private readonly Lock _lock = new();
    private readonly List<ISceneDriver> _drivers = [];
    private DateTimeOffset _simTime;
    private long _sequence;

    public SimulationEngine(SkyScene scene, ICaptureModel capture, DateTimeOffset startUtc)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(capture);
        Scene = scene;
        Capture = capture;
        _simTime = startUtc.ToUniversalTime();
        StartUtc = _simTime;
    }

    /// <summary>
    /// An engine with an <see cref="Camera.EmulatedCamera"/> for <paramref name="profile"/>; the scene's sensor noise comes
    /// from the profile.
    /// </summary>
    public static SimulationEngine WithCamera(SceneOptions scene, Camera.CameraProfile profile, DateTimeOffset startUtc)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(profile);
        var options = scene with { Sensor = profile.ToSensorOptions(scene.Sensor.NoiseMultiplier) };
        return new SimulationEngine(new SkyScene(options), new Camera.EmulatedCamera(profile), startUtc);
    }

    public SkyScene Scene { get; }

    public ICaptureModel Capture { get; }

    public DateTimeOffset StartUtc { get; }

    /// <summary>Start time of the next frame's exposure.</summary>
    public DateTimeOffset SimTimeUtc
    {
        get
        {
            lock (_lock)
            {
                return _simTime;
            }
        }
    }

    /// <summary>Sequence number the next frame will carry.</summary>
    public long NextSequence => Interlocked.Read(ref _sequence);

    public void AddDriver(ISceneDriver driver)
    {
        ArgumentNullException.ThrowIfNull(driver);
        lock (_lock)
        {
            _drivers.Add(driver);
        }
    }

    public void RemoveDriver(ISceneDriver driver)
    {
        lock (_lock)
        {
            _drivers.Remove(driver);
        }
    }

    /// <summary>Adds an object at the current capture resolution and returns its ground truth.</summary>
    public GroundTruthRecord Inject(SimObject obj)
    {
        var capture = Capture.Current;
        return Scene.Add(obj, capture.Width, capture.Height);
    }

    /// <summary>Renders the next frame and advances simulated time by one frame interval. The caller owns the frame.</summary>
    public Frame RenderNext()
    {
        lock (_lock)
        {
            var from = _simTime;
            Capture.BeforeFrame(this, from);
            var capture = Capture.Current;
            var settings = Capture.Settings;
            var interval = Capture.FrameInterval;
            var to = from + interval;
            foreach (var driver in _drivers)
            {
                driver.Advance(this, from, to);
            }

            var frame = Scene.Render(from, capture, _sequence, settings);
            _sequence++;
            _simTime = to;
            return frame;
        }
    }

    /// <summary>Jumps simulated time (e.g. to the start of a scenario) without rendering.</summary>
    public void SetTime(DateTimeOffset utc)
    {
        lock (_lock)
        {
            _simTime = utc.ToUniversalTime();
        }
    }

    public void Dispose() => Scene.Dispose();
}
