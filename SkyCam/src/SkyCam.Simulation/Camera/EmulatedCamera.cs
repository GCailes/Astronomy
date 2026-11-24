using SkyCam.Core;

namespace SkyCam.Simulation.Camera;

/// <summary>
/// A simulated camera driven by a <see cref="CameraProfile"/>. It accepts the same commands as a real camera
/// (<see cref="ICameraControl"/>), clamps them to the profile's limits, and turns its state into
/// <see cref="CaptureParameters"/>, so image brightness, noise and motion blur respond to the requested exposure and
/// gain (plan §6.3).
/// </summary>
/// <remarks>Thread-safe: commands may arrive from any thread while frames are rendered.</remarks>
public sealed class EmulatedCamera : ICaptureModel, ICameraControl, IHasCapabilities
{
    private readonly Lock _lock = new();
    private ProfileMode _mode;
    private double _fps;
    private bool _auto;
    private double _exposure;
    private double _gain;
    private double _autoExposureSeconds;

    public EmulatedCamera(CameraProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.Modes.Count == 0)
        {
            throw new ArgumentException("A camera profile needs at least one mode.", nameof(profile));
        }

        Profile = profile;
        _mode = profile.Modes[Math.Clamp(profile.DefaultMode, 0, profile.Modes.Count - 1)];
        _fps = _mode.FramesPerSecond;
        _auto = profile.Quirks.StartsInAutoExposure;
        _exposure = ClampExposure(profile.Exposure.Default);
        _gain = ClampGain(profile.Gain.Default);
        _autoExposureSeconds = ExposureSecondsFor(_exposure);
        Capabilities = profile.ToCapabilities();
    }

    public CameraProfile Profile { get; }

    public CameraCapabilities Capabilities { get; }

    /// <summary>Sky level above black, in output levels, that auto-exposure aims for.</summary>
    public double AutoExposureTargetDn { get; set; } = 40;

    public CaptureParameters Current
    {
        get
        {
            lock (_lock)
            {
                return new CaptureParameters(
                    _mode.Width,
                    _mode.Height,
                    EffectiveExposureSeconds(),
                    DnPerElectron(_gain),
                    IsMjpeg ? Profile.JpegQuality : 0);
            }
        }
    }

    public CameraSettings Settings
    {
        get
        {
            lock (_lock)
            {
                return new CameraSettings
                {
                    Width = _mode.Width,
                    Height = _mode.Height,
                    FramesPerSecond = Math.Round(1 / FrameIntervalCore().TotalSeconds, 3),
                    FourCC = _mode.FourCC,
                    AutoExposure = _auto,
                    Exposure = _auto ? Math.Round(Profile.Exposure.FromSeconds(_autoExposureSeconds), 3) : _exposure,
                    Gain = _gain,
                    Backend = "simulator",
                };
            }
        }
    }

    public TimeSpan FrameInterval
    {
        get
        {
            lock (_lock)
            {
                return FrameIntervalCore();
            }
        }
    }

    private bool IsMjpeg => string.Equals(_mode.FourCC, "MJPG", StringComparison.OrdinalIgnoreCase);

    /// <summary>Applies the non-null properties of <paramref name="requested"/> and returns what was accepted.</summary>
    public CameraSettings Apply(CameraSettings requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        lock (_lock)
        {
            if (requested.Width is not null || requested.Height is not null || requested.FourCC is not null)
            {
                _mode = ChooseMode(
                    requested.Width ?? _mode.Width,
                    requested.Height ?? _mode.Height,
                    requested.FourCC ?? _mode.FourCC);
                _fps = _mode.FramesPerSecond;
            }

            if (requested.FramesPerSecond is { } fps && fps > 0)
            {
                _fps = Math.Min(fps, _mode.FramesPerSecond);
            }

            var exposureLocked = Profile.Quirks.IgnoresExposureInMjpeg && IsMjpeg;
            if (!exposureLocked)
            {
                if (requested.AutoExposure is { } auto)
                {
                    _auto = auto;
                }

                if (requested.Exposure is { } exposure)
                {
                    _exposure = ClampExposure(exposure);
                    if (requested.AutoExposure is null)
                    {
                        _auto = false; // like most drivers: setting an exposure switches to manual
                    }
                }
            }

            if (requested.Gain is { } gain)
            {
                _gain = ClampGain(gain);
            }
        }

        return Settings;
    }

    public Task<CameraSettings> ApplyAsync(CameraSettings requested) => Task.FromResult(Apply(requested));

    public Task<CameraSettings> ReadBackAsync() => Task.FromResult(Settings);

    /// <summary>Runs auto-exposure against the scene's current sky brightness.</summary>
    public void BeforeFrame(SimulationEngine engine, DateTimeOffset frameStartUtc)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ProfileMode mode;
        double gain;
        lock (_lock)
        {
            if (!_auto)
            {
                return;
            }

            mode = _mode;
            gain = _gain;
        }

        var sky = engine.Scene.ZenithSkyElectronsPerSecond(frameStartUtc, mode.Width, mode.Height);
        var wanted = AutoExposureTargetDn / Math.Max(1e-9, sky * DnPerElectron(gain));
        var control = ClampExposure(Profile.Exposure.FromSeconds(Math.Clamp(wanted, 1e-6, 1e6)));
        lock (_lock)
        {
            _autoExposureSeconds = ExposureSecondsFor(control);
        }
    }

    /// <summary>Conversion gain for a gain setting: output levels per electron.</summary>
    public double DnPerElectron(double gain) =>
        Profile.DnPerElectronAtMinGain * Math.Pow(10, (gain - Profile.Gain.Min) * Profile.Gain.DbPerUnit / 20);

    /// <summary>Real integration time for an exposure control value (respecting the hardware limit).</summary>
    public double ExposureSecondsFor(double control) =>
        Math.Min(Profile.Exposure.ToSeconds(control), Profile.Exposure.MaxSeconds);

    private double EffectiveExposureSeconds() => _auto ? _autoExposureSeconds : ExposureSecondsFor(_exposure);

    private TimeSpan FrameIntervalCore()
    {
        var interval = 1 / Math.Max(_fps, 1e-3);
        if (Profile.Quirks.FrameRateLimitedByExposure)
        {
            interval = Math.Max(interval, EffectiveExposureSeconds());
        }

        return TimeSpan.FromSeconds(interval);
    }

    private double ClampExposure(double value)
    {
        var e = Profile.Exposure;
        var clamped = Math.Clamp(value, e.Min, e.Max);
        if (Profile.Quirks.QuantisesControls && e.Step > 0)
        {
            clamped = Math.Clamp(e.Min + (Math.Round((clamped - e.Min) / e.Step) * e.Step), e.Min, e.Max);
        }

        return clamped;
    }

    private double ClampGain(double value)
    {
        var g = Profile.Gain;
        var clamped = Math.Clamp(value, g.Min, g.Max);
        if (Profile.Quirks.QuantisesControls && g.Step > 0)
        {
            clamped = Math.Clamp(g.Min + (Math.Round((clamped - g.Min) / g.Step) * g.Step), g.Min, g.Max);
        }

        return clamped;
    }

    private ProfileMode ChooseMode(int width, int height, string fourCC)
    {
        static long Area(ProfileMode m) => (long)m.Width * m.Height;
        var area = (long)width * height;
        return Profile.Modes
            .OrderBy(m => m.Width == width && m.Height == height ? 0 : 1)
            .ThenBy(m => string.Equals(m.FourCC, fourCC, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(m => Math.Abs(Area(m) - area))
            .First();
    }
}
