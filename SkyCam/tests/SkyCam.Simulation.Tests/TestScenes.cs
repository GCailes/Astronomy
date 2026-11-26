using OpenCvSharp;
using SkyCam.Core;
using SkyCam.Simulation.Astronomy;
using SkyCam.Simulation.Camera;
using SkyCam.Simulation.Objects;
using SkyCam.Simulation.Rendering;

namespace SkyCam.Simulation.Tests;

internal static class TestScenes
{
    /// <summary>A dark night at the default site: 14 Dec 2026, 01:00 UTC (sun far below the horizon).</summary>
    public static readonly DateTimeOffset Night = new(2026, 12, 14, 1, 0, 0, TimeSpan.Zero);

    public static SceneOptions Options(ulong seed = 42) => new() { Seed = seed };

    /// <summary>
    /// The webcam profile with a textbook exposure control (0 = 1 s, 1 s limit) and gain 0-100, so timing tests keep
    /// round numbers whatever the measured profile says.
    /// </summary>
    public static CameraProfile IdealWebcam { get; } = CameraProfile.DefaultWebcam with
    {
        Exposure = new ExposureProfile { Units = ExposureUnits.Log2Seconds, Min = -13, Max = 0, Step = 1, Default = -5, MaxSeconds = 1.0 },
        Gain = new GainProfile { Min = 0, Max = 100, Step = 1, Default = 50, DbPerUnit = 0.24 },
    };

    /// <summary>A smaller frame for fast tests.</summary>
    public static CaptureParameters Small(double exposure = 0.5, double dnPerElectron = 0.1, int jpeg = 0) =>
        new(640, 360, exposure, dnPerElectron, jpeg);

    /// <summary>A bright, fixed meteor that starts near the zenith and moves east to west.</summary>
    public static MovingObject BrightMeteor(DateTimeOffset start, double magnitude = -2, double duration = 1.0) => new()
    {
        Type = "meteor",
        StartUtc = start,
        Label = "test",
        Start = Vec3.FromAltAz(70, 90),
        Direction = Vec3.FromAltAz(70, 90).TangentTowards(Vec3.FromAltAz(70, 270)),
        AngularSpeedDegPerSec = 20,
        Duration = duration,
        Light = new MeteorLightCurve(magnitude, duration),
    };

    public static bool Identical(Mat a, Mat b)
    {
        if (a.Size() != b.Size() || a.Type() != b.Type())
        {
            return false;
        }

        using var diff = new Mat();
        Cv2.Absdiff(a, b, diff);
        using var flat = diff.Reshape(1);
        return Cv2.CountNonZero(flat) == 0;
    }
}
