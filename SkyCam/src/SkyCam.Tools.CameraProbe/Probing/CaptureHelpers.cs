using System.Diagnostics;
using OpenCvSharp;
using SkyCam.Capture.OpenCv;
using SkyCam.Tools.CameraProbe.Model;

namespace SkyCam.Tools.CameraProbe.Probing;

/// <summary>OpenCV property ids (cv::VideoCaptureProperties), used as numbers so every one can be probed.</summary>
internal static class Prop
{
    public const int FrameWidth = 3;
    public const int FrameHeight = 4;
    public const int Fps = 5;
    public const int FourCC = 6;
    public const int Format = 8;
    public const int Brightness = 10;
    public const int Contrast = 11;
    public const int Saturation = 12;
    public const int Hue = 13;
    public const int Gain = 14;
    public const int Exposure = 15;
    public const int ConvertRgb = 16;
    public const int WhiteBalanceBlueU = 17;
    public const int Sharpness = 20;
    public const int AutoExposure = 21;
    public const int Gamma = 22;
    public const int Zoom = 27;
    public const int Focus = 28;
    public const int Backlight = 32;
    public const int Pan = 33;
    public const int Tilt = 34;
    public const int Roll = 35;
    public const int Iris = 36;
    public const int AutoFocus = 39;
    public const int AutoWb = 44;
    public const int WbTemperature = 45;
}

internal static class CaptureHelpers
{
    public static double Get(VideoCapture cap, int prop) => cap.Get((VideoCaptureProperties)prop);

    public static bool Set(VideoCapture cap, int prop, double value) => cap.Set((VideoCaptureProperties)prop, value);

    /// <summary>
    /// Requests a mode. The size goes first and the FOURCC last: on this camera under DSHOW, setting the size after
    /// the FOURCC silently falls back to YUY2 (1 fps at 4K instead of ~22 fps MJPG).
    /// </summary>
    public static void SetMode(VideoCapture cap, int width, int height, string? fourcc)
    {
        cap.Set(VideoCaptureProperties.FrameWidth, width);
        cap.Set(VideoCaptureProperties.FrameHeight, height);
        if (fourcc is { Length: 4 })
        {
            cap.Set(VideoCaptureProperties.FourCC, VideoWriter.FourCC(fourcc[0], fourcc[1], fourcc[2], fourcc[3]));
        }
    }

    /// <summary>
    /// Reads frames until the mean brightness has settled (two successive changes under 2 % or 1 DN), after at least
    /// <paramref name="minTime"/> and <paramref name="minFrames"/>, giving up at <paramref name="maxTime"/>.
    /// Drivers apply exposure a few frames late, so a fixed wait isn't enough.
    /// </summary>
    public static void SettleStable(VideoCapture cap, TimeSpan minTime, int minFrames, TimeSpan maxTime, CancellationToken ct)
    {
        using var frame = new Mat();
        using var small = new Mat();
        var sw = Stopwatch.StartNew();
        var frames = 0;
        var stableRuns = 0;
        double? previous = null;
        while (sw.Elapsed < maxTime)
        {
            ct.ThrowIfCancellationRequested();
            if (!cap.Read(frame) || frame.Empty())
            {
                continue;
            }

            frames++;
            Cv2.Resize(frame, small, new Size(160, 90), 0, 0, InterpolationFlags.Area);
            var s = Cv2.Mean(small);
            var mean = (s[0] + s[1] + s[2]) / 3;
            if (previous is { } p && Math.Abs(mean - p) <= Math.Max(1, 0.02 * p))
            {
                stableRuns++;
            }
            else
            {
                stableRuns = 0;
            }

            previous = mean;
            if (stableRuns >= 2 && frames >= minFrames && sw.Elapsed >= minTime)
            {
                return;
            }
        }
    }

    public static string? CurrentFourCC(VideoCapture cap) =>
        OpenCvWebcamSource.DecodeFourCC((int)cap.Get(VideoCaptureProperties.FourCC));

    /// <summary>Reads and discards frames for at least <paramref name="time"/> and <paramref name="minFrames"/> frames (capped at 3× the time).</summary>
    public static void Settle(VideoCapture cap, TimeSpan time, int minFrames, CancellationToken ct)
    {
        using var frame = new Mat();
        var sw = Stopwatch.StartNew();
        var frames = 0;
        while ((sw.Elapsed < time || frames < minFrames) && sw.Elapsed < (time * 3) + TimeSpan.FromSeconds(2))
        {
            ct.ThrowIfCancellationRequested();
            if (cap.Read(frame) && !frame.Empty())
            {
                frames++;
            }
        }
    }

    /// <summary>Reads frames for a window and returns interval statistics; the last frame is copied to <paramref name="last"/> if given.</summary>
    public static IntervalStats Measure(VideoCapture cap, TimeSpan window, int minFrames, TimeSpan maxWindow, CancellationToken ct, Mat? last = null)
    {
        using var frame = new Mat();
        using var small = new Mat();
        using var previous = new Mat();
        using var diff = new Mat();
        var arrivals = new List<double>();
        var failed = 0;
        var duplicates = 0;
        var sw = Stopwatch.StartNew();
        while ((sw.Elapsed < window || arrivals.Count < minFrames) && sw.Elapsed < maxWindow)
        {
            ct.ThrowIfCancellationRequested();
            if (cap.Read(frame) && !frame.Empty())
            {
                // MSMF hands out the same frame again when the camera is slower than its nominal rate (long
                // exposures), so only frames that differ from the previous one count as arrivals.
                Cv2.Resize(frame, small, new Size(320, 180), 0, 0, InterpolationFlags.Area);
                if (!previous.Empty() && previous.Size() == small.Size())
                {
                    Cv2.Absdiff(small, previous, diff);
                    var m = Cv2.Mean(diff);
                    if ((m[0] + m[1] + m[2]) / 3 < DuplicateThreshold)
                    {
                        duplicates++;
                        continue;
                    }
                }

                small.CopyTo(previous);
                arrivals.Add(sw.Elapsed.TotalSeconds);
            }
            else
            {
                failed++;
                if (failed > 50 && arrivals.Count == 0)
                {
                    break;
                }
            }
        }

        if (last is not null && !frame.Empty())
        {
            frame.CopyTo(last);
        }

        return IntervalStats.FromArrivals(arrivals, failed) with { DuplicateFrames = duplicates };
    }

    /// <summary>Mean absolute difference (grey levels, on a 320×180 copy) below which two frames are the same frame.</summary>
    public const double DuplicateThreshold = 0.02;

    /// <summary>Reads the next good frame into <paramref name="frame"/>.</summary>
    public static bool ReadFrame(VideoCapture cap, Mat frame, CancellationToken ct, int attempts = 20)
    {
        for (var i = 0; i < attempts; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (cap.Read(frame) && !frame.Empty())
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>An open OpenCV capture of one device on one backend that restores the OpenCV properties it changed.</summary>
internal sealed class CameraSession : IDisposable
{
    private readonly Dictionary<int, double> _initial = [];

    private CameraSession(VideoCapture capture, string backendName)
    {
        Capture = capture;
        BackendName = backendName;
    }

    public VideoCapture Capture { get; }

    public string BackendName { get; }

    public static CameraSession Open(int index, VideoCaptureAPIs api, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var cap = new VideoCapture(index, api);
        if (!cap.IsOpened())
        {
            cap.Dispose();
            throw new InvalidOperationException($"Cannot open device {index} with {api}.");
        }

        string name;
        try
        {
            name = cap.GetBackendName();
        }
        catch (OpenCVException)
        {
            name = api.ToString();
        }

        return new CameraSession(cap, name);
    }

    /// <summary>Remembers the current value of a property (once) so it is put back on dispose.</summary>
    public double Remember(int prop)
    {
        if (!_initial.TryGetValue(prop, out var v))
        {
            v = CaptureHelpers.Get(Capture, prop);
            _initial[prop] = v;
        }

        return v;
    }

    public void Dispose()
    {
        try
        {
            // Manual values first, auto flags last, so the auto modes end up as they were.
            var autos = new[] { Prop.AutoExposure, Prop.AutoWb, Prop.AutoFocus };
            foreach (var (prop, value) in _initial.Where(p => !autos.Contains(p.Key)))
            {
                try
                {
                    CaptureHelpers.Set(Capture, prop, value);
                }
                catch (OpenCVException)
                {
                }
            }

            foreach (var (prop, value) in _initial.Where(p => autos.Contains(p.Key)))
            {
                try
                {
                    CaptureHelpers.Set(Capture, prop, value);
                }
                catch (OpenCVException)
                {
                }
            }
        }
        finally
        {
            Capture.Release();
            Capture.Dispose();
        }
    }
}
