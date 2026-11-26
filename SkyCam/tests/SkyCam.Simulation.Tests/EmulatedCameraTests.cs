using OpenCvSharp;
using SkyCam.Core;
using SkyCam.Simulation.Camera;

namespace SkyCam.Simulation.Tests;

public class EmulatedCameraTests
{
    private static CameraProfile SmallProfile(CameraQuirks? quirks = null) => TestScenes.IdealWebcam with
    {
        Modes = [new ProfileMode(640, 360, "MJPG", 30), new ProfileMode(640, 360, "YUY2", 5), new ProfileMode(1280, 720, "MJPG", 30)],
        DefaultMode = 1,
        HotPixelFraction = 0,
        Quirks = quirks ?? new CameraQuirks { StartsInAutoExposure = false },
    };

    [Fact]
    public void Default_webcam_profile_has_the_measured_values_and_marks_the_rest()
    {
        var profile = CameraProfile.DefaultWebcam;
        Assert.Equal(0.47, profile.Exposure.MaxSeconds);
        Assert.Equal(ExposureUnits.Log2Seconds, profile.Exposure.Units);
        Assert.Equal(0.46, profile.Exposure.ToSeconds(0), 2);
        Assert.Equal(255, profile.Gain.Max);
        Assert.Contains(profile.Modes, m => m is { Width: 3840, Height: 2160, FourCC: "MJPG" });
        Assert.DoesNotContain(profile.Modes, m => m is { Width: 2560, Height: 1440 });
        Assert.Equal(1920, profile.Modes[profile.DefaultMode].Width);
        Assert.DoesNotContain("modes", profile.ToBeMeasured);
        Assert.DoesNotContain("exposure", profile.ToBeMeasured);
        Assert.Contains("readNoiseElectrons", profile.ToBeMeasured);
        Assert.Contains("still listed in toBeMeasured is an estimate", profile.Notes, StringComparison.Ordinal);
    }

    [Fact]
    public void Log2_offset_shifts_the_exposure_mapping_both_ways()
    {
        var exposure = new ExposureProfile { Units = ExposureUnits.Log2Seconds, Log2Offset = -1 };

        Assert.Equal(0.5, exposure.ToSeconds(0), 9);
        Assert.Equal(0.25, exposure.ToSeconds(-1), 9);
        Assert.Equal(0, exposure.FromSeconds(0.5), 9);
    }

    [Fact]
    public void Profile_round_trips_as_json()
    {
        var profile = CameraProfile.DefaultWebcam;
        var back = CameraProfile.Parse(profile.ToJson());
        Assert.Equal(profile.Name, back.Name);
        Assert.Equal(profile.Modes, back.Modes);
        Assert.Equal(profile.Exposure, back.Exposure);
        Assert.Equal(profile.Quirks, back.Quirks);
        Assert.Equal(profile.ToBeMeasured, back.ToBeMeasured);
    }

    [Fact]
    public void Exposure_is_clamped_to_the_one_second_limit()
    {
        var camera = new EmulatedCamera(SmallProfile());
        var applied = camera.Apply(new CameraSettings { Exposure = 3 }); // 8 s requested
        Assert.Equal(0, applied.Exposure);
        Assert.False(applied.AutoExposure);
        Assert.Equal(1.0, camera.Current.ExposureSeconds);

        // A profile whose control goes beyond 1 s still integrates for at most 1 s.
        var loose = new EmulatedCamera(SmallProfile() with { Exposure = SmallProfile().Exposure with { Max = 3 } });
        loose.Apply(new CameraSettings { Exposure = 3 });
        Assert.Equal(1.0, loose.Current.ExposureSeconds);
    }

    [Fact]
    public void Controls_are_quantised_and_clamped()
    {
        var camera = new EmulatedCamera(SmallProfile());
        var applied = camera.Apply(new CameraSettings { Exposure = -4.4, Gain = 250 });
        Assert.Equal(-4, applied.Exposure);
        Assert.Equal(100, applied.Gain);
        Assert.Equal(1.0 / 16, camera.Current.ExposureSeconds, 9);
    }

    [Fact]
    public void Frame_rate_drops_for_long_exposures()
    {
        var camera = new EmulatedCamera(SmallProfile());
        camera.Apply(new CameraSettings { FourCC = "MJPG", Exposure = -6 });
        Assert.Equal(TimeSpan.FromSeconds(1.0 / 30), camera.FrameInterval);
        camera.Apply(new CameraSettings { Exposure = 0 });
        Assert.Equal(TimeSpan.FromSeconds(1), camera.FrameInterval);
        Assert.Equal(1, camera.Settings.FramesPerSecond);
    }

    [Fact]
    public void Mode_selection_follows_the_request()
    {
        var camera = new EmulatedCamera(SmallProfile());
        Assert.Equal("YUY2", camera.Settings.FourCC);
        Assert.Equal(0, camera.Current.JpegQuality);

        var applied = camera.Apply(new CameraSettings { Width = 1280, Height = 720 });
        Assert.Equal(1280, applied.Width);
        Assert.Equal("MJPG", applied.FourCC);
        Assert.Equal(85, camera.Current.JpegQuality);
    }

    [Fact]
    public void Quirk_ignores_exposure_in_mjpeg()
    {
        var camera = new EmulatedCamera(SmallProfile(new CameraQuirks { IgnoresExposureInMjpeg = true, StartsInAutoExposure = true }));
        camera.Apply(new CameraSettings { FourCC = "MJPG" });
        var applied = camera.Apply(new CameraSettings { AutoExposure = false, Exposure = -2 });
        Assert.True(applied.AutoExposure);

        camera.Apply(new CameraSettings { FourCC = "YUY2" });
        applied = camera.Apply(new CameraSettings { AutoExposure = false, Exposure = -2 });
        Assert.False(applied.AutoExposure);
        Assert.Equal(-2, applied.Exposure);
    }

    [Fact]
    public void Brightness_responds_to_exposure_and_gain()
    {
        using var engine = SimulationEngine.WithCamera(TestScenes.Options(), SmallProfile(), TestScenes.Night);
        var camera = (EmulatedCamera)engine.Capture;

        camera.Apply(new CameraSettings { Exposure = -3, Gain = 0 });
        var shortExposure = SkyLevel(engine);
        camera.Apply(new CameraSettings { Exposure = -1 });
        var longExposure = SkyLevel(engine);
        camera.Apply(new CameraSettings { Gain = 25 }); // +6 dB
        var moreGain = SkyLevel(engine);

        Assert.InRange(longExposure / shortExposure, 3.5, 4.5);
        Assert.InRange(moreGain / longExposure, 1.8, 2.2);
    }

    [Fact]
    public void Noise_responds_to_gain()
    {
        using var engine = SimulationEngine.WithCamera(TestScenes.Options(), SmallProfile() with { BlackLevelDn = 60 }, TestScenes.Night);
        var camera = (EmulatedCamera)engine.Capture;
        camera.Apply(new CameraSettings { Exposure = -5, Gain = 50 });
        var low = DarkNoise(engine);
        camera.Apply(new CameraSettings { Gain = 100 });
        var high = DarkNoise(engine);
        Assert.InRange(high / low, 3.5, 4.5); // +12 dB
    }

    [Fact]
    public void Longer_exposures_smear_moving_objects()
    {
        using var engine = SimulationEngine.WithCamera(TestScenes.Options(), SmallProfile(), TestScenes.Night);
        var camera = (EmulatedCamera)engine.Capture;
        engine.Inject(TestScenes.BrightMeteor(TestScenes.Night, magnitude: -4, duration: 2));

        camera.Apply(new CameraSettings { Exposure = -5 });
        var shortTrail = TrailPixels(engine);
        camera.Apply(new CameraSettings { Exposure = -1 });
        var longTrail = TrailPixels(engine);
        Assert.True(longTrail > shortTrail * 4, $"short {shortTrail} px, long {longTrail} px");
    }

    [Fact]
    public async Task Auto_exposure_adapts_to_twilight()
    {
        var dusk = new DateTimeOffset(2026, 12, 13, 16, 15, 0, TimeSpan.Zero);
        using var engine = SimulationEngine.WithCamera(TestScenes.Options(), SmallProfile(new CameraQuirks { StartsInAutoExposure = true }), dusk);
        var camera = (EmulatedCamera)engine.Capture;
        using (engine.RenderNext())
        {
        }

        var twilight = camera.Current.ExposureSeconds;
        engine.SetTime(TestScenes.Night);
        using (engine.RenderNext())
        {
        }

        var night = camera.Current.ExposureSeconds;
        Assert.True(night > twilight * 8, $"twilight {twilight} s, night {night} s");
        var readBack = await camera.ReadBackAsync();
        Assert.True(readBack.AutoExposure);
    }

    [Fact]
    public async Task InProcess_source_passes_commands_to_the_camera()
    {
        var engine = SimulationEngine.WithCamera(TestScenes.Options(), SmallProfile(), TestScenes.Night);
        await using var source = new InProcessSimSource(new InProcessSimOptions { Speed = 0, MaxFrames = 1 }, TimeProvider.System, engine, ownsEngine: true);
        Assert.True(source.Capabilities.SupportsControl);
        Assert.Equal(new ValueRange(-13, 0, 1), source.Capabilities.Exposure);
        var applied = await source.ApplyAsync(new CameraSettings { Exposure = -2, Gain = 10 });
        Assert.Equal(-2, applied.Exposure);
        await source.StartAsync(CancellationToken.None);
        using var frame = await source.Frames.ReadAsync();
        Assert.Equal(-2, frame.Settings.Exposure);
        Assert.Equal(10, frame.Settings.Gain);
    }

    private static double SkyLevel(SimulationEngine engine)
    {
        using var frame = engine.RenderNext();
        using var centre = new Mat(frame.Image, new Rect(280, 140, 80, 80));
        return Cv2.Mean(centre).Val1 - CameraProfile.DefaultWebcam.BlackLevelDn;
    }

    private static double DarkNoise(SimulationEngine engine)
    {
        using var frame = engine.RenderNext();
        using var strip = new Mat(frame.Image, new Rect(0, 0, 100, 360));
        Cv2.MeanStdDev(strip, out _, out var std);
        return std.Val1;
    }

    private static int TrailPixels(SimulationEngine engine)
    {
        engine.SetTime(TestScenes.Night + TimeSpan.FromSeconds(0.5));
        using var frame = engine.RenderNext();
        using var grey = new Mat();
        Cv2.CvtColor(frame.Image, grey, ColorConversionCodes.BGR2GRAY);
        using var mask = new Mat();
        Cv2.Threshold(grey, mask, 200, 255, ThresholdTypes.Binary);
        return Cv2.CountNonZero(mask);
    }
}
