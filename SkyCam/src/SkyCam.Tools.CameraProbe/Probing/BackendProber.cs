using System.Globalization;
using OpenCvSharp;
using SkyCam.Core;
using SkyCam.Tools.CameraProbe.Analysis;
using SkyCam.Tools.CameraProbe.Devices;
using SkyCam.Tools.CameraProbe.Model;

namespace SkyCam.Tools.CameraProbe.Probing;

/// <summary>Runs the probe steps on one device under one OpenCV backend.</summary>
internal sealed class BackendProber
{
    private static readonly (int W, int H)[] CommonSizes =
    [
        (3840, 2160), (2560, 1440), (1920, 1080), (1280, 720), (640, 480),
    ];

    private readonly ProbeOptions _options;
    private readonly CaptureBackend _backend;
    private readonly int _index;
    private readonly int _dshowIndex;
    private readonly IReadOnlyList<DirectShowFormat> _advertised;
    private readonly IReadOnlyList<DirectShowControl> _driverControls;
    private readonly string _samplesDir;
    private readonly bool _saveExtraSamples;
    private readonly List<string> _samples = [];
    private readonly CancellationToken _ct;

    public BackendProber(
        ProbeOptions options,
        CaptureBackend backend,
        int index,
        int dshowIndex,
        IReadOnlyList<DirectShowFormat> advertised,
        IReadOnlyList<DirectShowControl> driverControls,
        string samplesDir,
        bool saveExtraSamples,
        CancellationToken ct)
    {
        _options = options;
        _backend = backend;
        _index = index;
        _dshowIndex = dshowIndex;
        _advertised = advertised;
        _driverControls = driverControls;
        _samplesDir = samplesDir;
        _saveExtraSamples = saveExtraSamples;
        _ct = ct;
    }

    private string Tag => _backend == CaptureBackend.DShow ? "dshow" : "msmf";

    private VideoCaptureAPIs Api => _backend == CaptureBackend.DShow ? VideoCaptureAPIs.DSHOW : VideoCaptureAPIs.MSMF;

    public BackendReport Run(Func<BackendReport, BackendReport> checkpoint)
    {
        var report = new BackendReport { Backend = Tag.ToUpperInvariant(), DeviceIndex = _index };
        try
        {
            if (!_options.SkipModes)
            {
                Log("Modes");
                report = checkpoint(report with { Opened = true, Modes = ProbeModes() });
                Log("MJPEG passthrough");
                report = checkpoint(report with { Passthrough = ProbePassthrough(report.Modes) });
            }

            if (!_options.SkipControls)
            {
                Log("Controls");
                var (setup, controls) = ProbeControls();
                report = checkpoint(report with { Opened = true, ControlSetup = setup, Controls = controls });
            }

            if (!_options.SkipExposure)
            {
                Log("Exposure sweep");
                var (sweep, dark) = ProbeExposure();
                report = checkpoint(report with { Opened = true, ExposureSweep = sweep, LongExposureLook = dark });
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  {Tag}: {ex.GetType().Name}: {ex.Message}");
            report = report with { Error = $"{ex.GetType().Name}: {ex.Message}" };
        }

        return report with { SampleFiles = [.. _samples] };
    }

    // ---------------------------------------------------------------- modes

    /// <summary>
    /// Under DSHOW the FOURCC picks the format (and must follow the size). Under MSMF, setting a FOURCC breaks reads
    /// on this camera (OpenCV "_step >= minstep"), so only the size is requested and the backend picks the format.
    /// </summary>
    private void SetMode(VideoCapture cap, int w, int h, string? fourcc = "MJPG") =>
        CaptureHelpers.SetMode(cap, w, h, _backend == CaptureBackend.Msmf ? null : fourcc);

    private List<ModeResult> ProbeModes()
    {
        var requests = new List<(int W, int H, string F)>();
        var advertised = _advertised
            .Where(f => f.FourCC.Length == 4)
            .Where(f => !_options.Quick || f.Width >= 1280 || (f.Width == 640 && f.Height == 480))
            .OrderByDescending(f => f.FourCC == "MJPG")
            .ThenByDescending(f => f.Width * f.Height);
        foreach (var f in advertised)
        {
            requests.Add((f.Width, f.Height, f.FourCC));
        }

        foreach (var fourcc in new[] { "MJPG", "YUY2" })
        {
            foreach (var (w, h) in CommonSizes)
            {
                requests.Add((w, h, fourcc));
            }
        }

        if (_backend == CaptureBackend.Msmf)
        {
            // The format can't be chosen (see SetMode); probe each size once.
            requests = requests.Select(r => (r.W, r.H, "auto")).ToList();
        }

        requests = requests.Distinct().ToList();
        var results = new List<ModeResult>();
        var measured = new Dictionary<string, string>();
        using var session = CameraSession.Open(_index, Api, _ct);
        var cap = session.Capture;
        using var frame = new Mat();
        var window = TimeSpan.FromSeconds(_options.Quick ? 1.5 : 3);
        foreach (var (w, h, f) in requests)
        {
            _ct.ThrowIfCancellationRequested();
            var switchTimer = System.Diagnostics.Stopwatch.StartNew();
            SetMode(cap, w, h, f == "auto" ? null : f);
            if (!CaptureHelpers.ReadFrame(cap, frame, _ct))
            {
                results.Add(new ModeResult { RequestedWidth = w, RequestedHeight = h, RequestedFourCC = f, Accepted = false });
                Log($"  {w}x{h} {f}: no frames");
                continue;
            }

            var switchSeconds = switchTimer.Elapsed.TotalSeconds;
            var actualFourcc = CaptureHelpers.CurrentFourCC(cap);
            var reportedFps = cap.Get(VideoCaptureProperties.Fps);
            var key = $"{frame.Width}x{frame.Height} {actualFourcc}";
            var accepted = frame.Width == w && frame.Height == h && (f == "auto" || actualFourcc is null || actualFourcc == f);
            var result = new ModeResult
            {
                RequestedWidth = w,
                RequestedHeight = h,
                RequestedFourCC = f,
                Accepted = accepted,
                ActualWidth = frame.Width,
                ActualHeight = frame.Height,
                ActualFourCC = actualFourcc,
                ReportedFps = reportedFps > 0 ? Math.Round(reportedFps, 3) : null,
                SwitchSeconds = Math.Round(switchSeconds, 2),
            };

            if (measured.TryGetValue(key, out var first))
            {
                results.Add(result with { SameAs = first });
                Log($"  {w}x{h} {f}: -> {key} (measured already)");
                continue;
            }

            CaptureHelpers.Settle(cap, TimeSpan.FromSeconds(_options.Quick ? 0.4 : 0.8), 2, _ct);
            var timing = CaptureHelpers.Measure(cap, window, 4, TimeSpan.FromSeconds(10), _ct, frame);
            var mean = frame.Empty() ? (double?)null : Math.Round(FrameStats.Measure(frame).Mean, 2);
            measured[key] = $"{w}x{h} {f}";
            results.Add(result with { Timing = timing, MeanBrightness = mean });
            Log($"  {w}x{h} {f}: {key}, {timing.MeasuredFps:0.0} fps (reported {reportedFps:0.##}), jitter {timing.StdDevIntervalMs:0.0} ms, switch {switchSeconds:0.0} s");
        }

        // A full-resolution sample at the driver's default (auto) settings.
        SetMode(cap, 3840, 2160);
        CaptureHelpers.SettleStable(cap, TimeSpan.FromSeconds(1.5), 3, TimeSpan.FromSeconds(8), _ct);
        if (CaptureHelpers.ReadFrame(cap, frame, _ct))
        {
            SaveSample(frame, $"desk-auto-{Tag}-{frame.Width}x{frame.Height}.jpg");
        }

        return results;
    }

    // ---------------------------------------------------------------- passthrough

    private PassthroughResult ProbePassthrough(IReadOnlyList<ModeResult> modes)
    {
        var attempts = new List<string>();
        var mjpg = VideoWriter.FourCC('M', 'J', 'P', 'G');
        var methods = _backend == CaptureBackend.DShow
            ? new[] { ("CONVERT_RGB=0", Prop.ConvertRgb, 0.0), ("FORMAT=-1", Prop.Format, -1.0) }
            : new[] { ("FOURCC=MJPG", Prop.FourCC, (double)mjpg), ("FORMAT=-1", Prop.Format, -1.0), ("CONVERT_RGB=0", Prop.ConvertRgb, 0.0) };
        foreach (var (name, prop, value) in methods)
        {
            _ct.ThrowIfCancellationRequested();
            using var session = CameraSession.Open(_index, Api, _ct);
            var cap = session.Capture;
            if (prop != Prop.FourCC)
            {
                session.Remember(prop);
            }

            var before = CaptureHelpers.Set(cap, prop, value);
            SetMode(cap, 3840, 2160);
            var after = CaptureHelpers.Set(cap, prop, value);
            using var frame = new Mat();
            bool got;
            try
            {
                got = CaptureHelpers.ReadFrame(cap, frame, _ct);
            }
            catch (OpenCVException ex)
            {
                attempts.Add($"{name}: set {before}/{after}, read threw \"{ex.Message}\"");
                Log($"  {attempts[^1]}");
                continue;
            }

            if (!got)
            {
                attempts.Add($"{name}: set {before}/{after}, no frames");
                Log($"  {attempts[^1]}");
                continue;
            }

            var length = RawJpegLength(frame);
            attempts.Add($"{name}: set {before}/{after}, frame {frame.Width}x{frame.Height} {frame.Type()} -> {(length > 0 ? $"JPEG {length} bytes" : "decoded image")}");
            Log($"  {attempts[^1]}");
            if (length <= 0)
            {
                continue;
            }

            SaveRaw(frame, length, $"camera-mjpeg-{Tag}-3840x2160.jpg");
            var sizes = new List<MjpegSize>();
            var mjpgModes = modes.Where(m => m.Accepted && m.SameAs is null && m.ActualFourCC == "MJPG")
                .Select(m => (m.ActualWidth, m.ActualHeight)).Distinct();
            foreach (var (w, h) in mjpgModes)
            {
                _ct.ThrowIfCancellationRequested();
                SetMode(cap, w, h);
                CaptureHelpers.Set(cap, prop, value);
                sizes.Add(MeasureJpegSizes(cap, w, h));
                Log($"  {w}x{h}: {sizes[^1].MeanBytes / 1024:0} KiB/frame mean ({sizes[^1].MinBytes / 1024}-{sizes[^1].MaxBytes / 1024}), {sizes[^1].MeasuredFps:0.0} fps");
            }

            return new PassthroughResult { Works = true, Method = name, Attempts = attempts, FrameSizes = sizes };
        }

        return new PassthroughResult { Works = false, Attempts = attempts };
    }

    private MjpegSize MeasureJpegSizes(VideoCapture cap, int w, int h)
    {
        using var frame = new Mat();
        var lengths = new List<int>();
        var arrivals = new List<double>();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        CaptureHelpers.Settle(cap, TimeSpan.FromSeconds(0.5), 2, _ct);
        var window = TimeSpan.FromSeconds(_options.Quick ? 1.5 : 3);
        sw.Restart();
        while (sw.Elapsed < window || lengths.Count < 3)
        {
            _ct.ThrowIfCancellationRequested();
            if (sw.Elapsed > TimeSpan.FromSeconds(10))
            {
                break;
            }

            if (cap.Read(frame) && !frame.Empty())
            {
                var len = RawJpegLength(frame);
                if (len > 0)
                {
                    lengths.Add(len);
                    arrivals.Add(sw.Elapsed.TotalSeconds);
                }
            }
        }

        var timing = IntervalStats.FromArrivals(arrivals, 0);
        return lengths.Count == 0
            ? new MjpegSize(w, h, 0, 0, 0, 0, 0)
            : new MjpegSize(w, h, lengths.Count, Math.Round(lengths.Average()), lengths.Min(), lengths.Max(), timing.MeasuredFps);
    }

    private static unsafe int RawJpegLength(Mat frame)
    {
        if (frame.Depth() != MatType.CV_8U || frame.Channels() != 1 || !frame.IsContinuous())
        {
            return -1;
        }

        var bytes = (int)(frame.Total() * frame.ElemSize());
        return JpegBytes.Length(new ReadOnlySpan<byte>((void*)frame.Data, bytes));
    }

    private unsafe void SaveRaw(Mat frame, int length, string name)
    {
        if (_samples.Count >= 5 || !_saveExtraSamples)
        {
            return;
        }

        var path = Path.Combine(_samplesDir, name);
        File.WriteAllBytes(path, new ReadOnlySpan<byte>((void*)frame.Data, length).ToArray());
        _samples.Add(name);
    }

    // ---------------------------------------------------------------- controls

    private enum Visibility
    {
        Luma,
        Colour,
        Detail,
        Geometry,
    }

    private sealed record ControlSpec(string Name, int Prop, string? DriverName, Visibility Visibility);

    private static readonly ControlSpec[] Specs =
    [
        new("Exposure", Prop.Exposure, "Exposure", Visibility.Luma),
        new("Gain", Prop.Gain, "Gain", Visibility.Luma),
        new("Brightness", Prop.Brightness, "Brightness", Visibility.Luma),
        new("Contrast", Prop.Contrast, "Contrast", Visibility.Luma),
        new("Gamma", Prop.Gamma, "Gamma", Visibility.Luma),
        new("BacklightCompensation", Prop.Backlight, "BacklightCompensation", Visibility.Luma),
        new("Saturation", Prop.Saturation, "Saturation", Visibility.Colour),
        new("Hue", Prop.Hue, "Hue", Visibility.Colour),
        new("WhiteBalanceBlueU", Prop.WhiteBalanceBlueU, "WhiteBalance", Visibility.Colour),
        new("WbTemperature", Prop.WbTemperature, "WhiteBalance", Visibility.Colour),
        new("Sharpness", Prop.Sharpness, "Sharpness", Visibility.Detail),
        new("Focus", Prop.Focus, "Focus", Visibility.Detail),
        new("Zoom", Prop.Zoom, "Zoom", Visibility.Geometry),
        new("Pan", Prop.Pan, "Pan", Visibility.Geometry),
        new("Tilt", Prop.Tilt, "Tilt", Visibility.Geometry),
        new("Roll", Prop.Roll, "Roll", Visibility.Geometry),
        new("Iris", Prop.Iris, "Iris", Visibility.Luma),
    ];

    private const double BaseExposure = -5;

    /// <summary>AUTO_EXPOSURE value for manual: 0 works on both backends (MSMF treats 0.25 as auto).</summary>
    private const double ManualExposure = 0;

    private sealed class Baseline
    {
        public required Mat Frame { get; init; }

        public required Rect Region { get; init; }

        public required Dictionary<string, (double Mean, double Noise)> Metrics { get; init; }

        public double DiffNoise { get; init; }
    }

    private (ControlTestSetup, List<ControlResult>) ProbeControls()
    {
        using var session = CameraSession.Open(_index, Api, _ct);
        var cap = session.Capture;
        SetMode(cap, 1920, 1080);
        foreach (var p in Specs.Select(s => s.Prop).Concat([Prop.AutoExposure, Prop.AutoWb, Prop.AutoFocus]))
        {
            session.Remember(p);
        }

        // A fixed manual exposure and white balance so the auto loops can't hide, fake or drift changes.
        CaptureHelpers.Set(cap, Prop.AutoExposure, ManualExposure);
        CaptureHelpers.Set(cap, Prop.Exposure, BaseExposure);
        CaptureHelpers.Set(cap, Prop.AutoWb, 0);
        CaptureHelpers.SettleStable(cap, TimeSpan.FromSeconds(1.5), 4, TimeSpan.FromSeconds(8), _ct);
        var baseline = MeasureBaseline(cap);
        var w = (int)cap.Get(VideoCaptureProperties.FrameWidth);
        var h = (int)cap.Get(VideoCaptureProperties.FrameHeight);
        var setup = new ControlTestSetup
        {
            Width = w,
            Height = h,
            FourCC = CaptureHelpers.CurrentFourCC(cap),
            Description = $"Manual exposure {BaseExposure} (auto-exposure off) unless noted; each control set, read back, then returned to its initial value. 'Changed' = beyond {ChangeDetector.NoiseFactor}σ of frame-to-frame noise over 6 baseline frames, and above a small floor.",
            BrightRegion = [baseline.Region.X, baseline.Region.Y, baseline.Region.Width, baseline.Region.Height],
            BaselineMean = Math.Round(baseline.Metrics["mean"].Mean, 2),
            BaselineRegionMean = Math.Round(baseline.Metrics["region"].Mean, 2),
            NoiseMean = Math.Round(baseline.Metrics["mean"].Noise, 3),
            NoiseRegionMean = Math.Round(baseline.Metrics["region"].Noise, 3),
        };
        Log($"  baseline {w}x{h}: mean {setup.BaselineMean} (noise {setup.NoiseMean}), region {setup.BaselineRegionMean} (noise {setup.NoiseRegionMean})");

        var results = new List<ControlResult>();
        foreach (var spec in Specs)
        {
            _ct.ThrowIfCancellationRequested();
            try
            {
                results.Add(TestControl(cap, session, spec));
                var r = results[^1];
                Log($"  {spec.Name,-22} {r.Verdict,-13} readback {(r.ReadBackFollows ? "follows" : "no")}  {string.Join("; ", r.Trials.Select(t => $"{t.Requested}->{t.ReadBack} [{string.Join(",", t.Changed)}]"))}");
            }
            catch (OpenCVException ex)
            {
                results.Add(new ControlResult { Name = spec.Name, PropertyId = spec.Prop, Verdict = "error", Notes = ex.Message });
            }
        }

        results.Add(TestAuto(cap, session, "AutoExposure", Prop.AutoExposure, [0.75, 0.25, 1, 0, 3], "Exposure", baseline,
            () => { CaptureHelpers.Set(cap, Prop.AutoExposure, ManualExposure); CaptureHelpers.Set(cap, Prop.Exposure, -11); }, settleSeconds: 3));
        results.Add(TestAuto(cap, session, "AutoWb", Prop.AutoWb, [1, 0], "WhiteBalance", baseline,
            () => { CaptureHelpers.Set(cap, Prop.AutoWb, 0); CaptureHelpers.Set(cap, Prop.WbTemperature, 2800); CaptureHelpers.Set(cap, Prop.WhiteBalanceBlueU, 2800); }, settleSeconds: 3));
        results.Add(TestAuto(cap, session, "AutoFocus", Prop.AutoFocus, [1, 0], "Focus", baseline,
            () => { CaptureHelpers.Set(cap, Prop.AutoFocus, 0); CaptureHelpers.Set(cap, Prop.Focus, 0); }, settleSeconds: 3));
        foreach (var r in results.TakeLast(3))
        {
            Log($"  {r.Name,-22} {r.Verdict,-13} {string.Join("; ", r.Trials.Select(t => $"{t.Requested}->{t.ReadBack} auto={t.DriverAuto} [{string.Join(",", t.Changed)}]"))}");
        }

        baseline.Frame.Dispose();
        return (setup, results);
    }

    private Baseline MeasureBaseline(VideoCapture cap)
    {
        var frames = new List<Mat>();
        try
        {
            for (var i = 0; i < 6; i++)
            {
                var m = new Mat();
                if (!CaptureHelpers.ReadFrame(cap, m, _ct))
                {
                    m.Dispose();
                    throw new IOException("No frames for the control baseline.");
                }

                frames.Add(m);
            }

            var region = BrightRegion.Choose(frames);
            var samples = frames.Select(f => Sample(f, region)).ToList();
            var metrics = new Dictionary<string, (double, double)>();
            foreach (var key in samples[0].Keys)
            {
                var values = samples.Select(s => s[key]).ToList();
                metrics[key] = (values.Average(), ChangeDetector.Noise(values));
            }

            var diffs = new List<double>();
            for (var i = 1; i < frames.Count; i++)
            {
                diffs.Add(FrameStats.MeanAbsDiff(frames[0], frames[i]));
            }

            return new Baseline { Frame = frames[^1].Clone(), Region = region, Metrics = metrics, DiffNoise = diffs.Max() };
        }
        finally
        {
            foreach (var f in frames)
            {
                f.Dispose();
            }
        }
    }

    private static Dictionary<string, double> Sample(Mat frame, Rect region)
    {
        var s = FrameStats.Measure(frame);
        using var roi = new Mat(frame, region);
        using var gray = new Mat();
        Cv2.CvtColor(roi, gray, ColorConversionCodes.BGR2GRAY);
        return new Dictionary<string, double>
        {
            ["mean"] = s.Mean,
            ["region"] = Cv2.Mean(gray)[0],
            ["sigma"] = s.StdDev,
            ["saturation"] = s.MeanSaturation,
            ["blueRed"] = s.BlueRedRatio,
            ["sharpness"] = s.Sharpness,
        };
    }

    // Absolute and relative floors per metric.
    private static readonly Dictionary<string, (double Abs, double Rel)> Floors = new()
    {
        ["mean"] = (1.0, 0.02),
        ["region"] = (1.5, 0.02),
        ["sigma"] = (0.5, 0.03),
        ["saturation"] = (2.0, 0.05),
        ["blueRed"] = (0.02, 0.03),
        ["sharpness"] = (1.0, 0.10),
    };

    private ControlTrial MeasureTrial(VideoCapture cap, Baseline baseline, double requested, bool setOk, double readBack, double settleSeconds)
    {
        CaptureHelpers.SettleStable(cap, TimeSpan.FromSeconds(settleSeconds), 3, TimeSpan.FromSeconds((settleSeconds * 3) + 3), _ct);
        using var a = new Mat();
        using var b = new Mat();
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!CaptureHelpers.ReadFrame(cap, a, _ct) || !CaptureHelpers.ReadFrame(cap, b, _ct))
        {
            throw new IOException("No frames during a control trial.");
        }

        var intervalMs = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        var sa = Sample(a, baseline.Region);
        var sb = Sample(b, baseline.Region);
        var avg = sa.Keys.ToDictionary(k => k, k => (sa[k] + sb[k]) / 2);
        var changed = new List<string>();
        foreach (var (key, (mean, noise)) in baseline.Metrics)
        {
            var (abs, rel) = Floors[key];
            if (ChangeDetector.IsChange(avg[key], mean, noise, abs, rel))
            {
                changed.Add(key);
            }
        }

        var diff = a.Size() == baseline.Frame.Size() ? FrameStats.MeanAbsDiff(a, baseline.Frame) : double.NaN;
        if (diff > Math.Max(2.5 * baseline.DiffNoise, baseline.DiffNoise + 1.5))
        {
            changed.Add("diff");
        }

        return new ControlTrial
        {
            Requested = requested,
            SetReturned = setOk,
            ReadBack = readBack,
            Mean = Math.Round(avg["mean"], 2),
            RegionMean = Math.Round(avg["region"], 2),
            StdDev = Math.Round(avg["sigma"], 2),
            Saturation = Math.Round(avg["saturation"], 2),
            BlueRed = Math.Round(avg["blueRed"], 4),
            Sharpness = Math.Round(avg["sharpness"], 1),
            DiffFromBaseline = Math.Round(diff, 2),
            FrameIntervalMs = Math.Round(intervalMs, 1),
            Changed = changed,
        };
    }

    private ControlResult TestControl(VideoCapture cap, CameraSession session, ControlSpec spec)
    {
        var initial = session.Remember(spec.Prop);
        var driver = _driverControls.FirstOrDefault(c => c.Name == spec.DriverName);
        var trialValues = TrialValues(spec, driver, initial);
        var trials = new List<ControlTrial>();
        var anySet = false;
        string? conditions = null;
        if (spec.Visibility == Visibility.Colour)
        {
            CaptureHelpers.Set(cap, Prop.AutoWb, 0);
            conditions = "auto white balance off";
        }
        else if (spec.Prop == Prop.Focus)
        {
            CaptureHelpers.Set(cap, Prop.AutoFocus, 0);
            conditions = "autofocus off";
        }

        // A fresh baseline for each control, so slow drift (room light, sensor warming) isn't mistaken for an effect.
        CaptureHelpers.SettleStable(cap, TimeSpan.FromSeconds(0.5), 3, TimeSpan.FromSeconds(5), _ct);
        var baseline = MeasureBaseline(cap);

        foreach (var v in trialValues)
        {
            var ok = CaptureHelpers.Set(cap, spec.Prop, v);
            anySet |= ok;
            var rb = CaptureHelpers.Get(cap, spec.Prop);
            var settle = spec.Prop == Prop.Exposure ? Math.Max(0.8, 3 * ExposureAnalysis.Log2ToSeconds(v)) : 0.8;
            trials.Add(MeasureTrial(cap, baseline, v, ok, rb, settle));
        }

        baseline.Frame.Dispose();

        // Back to where it started (and the shared manual exposure) before the next control.
        CaptureHelpers.Set(cap, spec.Prop, initial);
        CaptureHelpers.Set(cap, Prop.Exposure, BaseExposure);
        CaptureHelpers.Settle(cap, TimeSpan.FromSeconds(0.6), 3, _ct);

        var tolerance = Math.Max(0.01, (driver?.Step ?? 1) / 2.0);
        var follows = trials.Count > 0 && trials.Count(t => Math.Abs(t.ReadBack - t.Requested) <= tolerance) * 2 >= trials.Count;
        var changes = trials.Any(t => t.Changed.Count > 0);
        var supported = driver is not null || anySet || follows;
        return new ControlResult
        {
            Name = spec.Name,
            PropertyId = spec.Prop,
            Initial = initial,
            RangeMin = driver?.Min,
            RangeMax = driver?.Max,
            RangeStep = driver?.Step,
            DriverDefault = driver?.Default,
            Conditions = conditions,
            Trials = trials,
            ReadBackFollows = follows,
            ImageChanges = changes,
            Verdict = ChangeDetector.Verdict(supported, follows, changes, spec.Visibility == Visibility.Luma),
            Notes = driver is null ? "Not exposed by the driver's DirectShow interfaces." : null,
        };
    }

    private static List<double> TrialValues(ControlSpec spec, DirectShowControl? driver, double initial)
    {
        if (spec.Prop == Prop.Exposure)
        {
            return [-10, -7, -3];
        }

        if (driver is null)
        {
            return [initial + 1, initial + 10];
        }

        var step = Math.Max(1, driver.Step);
        double Snap(double x) => driver.Min + (Math.Round((x - driver.Min) / step) * step);
        var values = new[] { driver.Min, Snap((driver.Min + driver.Max) / 2.0), driver.Max }
            .Where(x => Math.Abs(x - initial) > 0.5)
            .Distinct()
            .ToList();
        return values.Count > 0 ? values : [Snap(driver.Min + step)];
    }

    private ControlResult TestAuto(
        VideoCapture cap,
        CameraSession session,
        string name,
        int prop,
        double[] values,
        string driverName,
        Baseline baseline,
        Action setManual,
        double settleSeconds)
    {
        var initial = session.Remember(prop);
        var trials = new List<ControlTrial>();
        try
        {
            setManual();
            CaptureHelpers.Settle(cap, TimeSpan.FromSeconds(settleSeconds), 3, _ct);
            var manual = MeasureBaseline(cap);
            var manualTrial = MeasureTrial(cap, manual, double.NaN, true, CaptureHelpers.Get(cap, prop), 0.2) with
            {
                Changed = ["(manual reference)"],
            };
            trials.Add(manualTrial with { DriverAuto = DriverAuto(driverName, out var dv0), DriverValue = dv0 });
            foreach (var v in values)
            {
                var ok = CaptureHelpers.Set(cap, prop, v);
                var rb = CaptureHelpers.Get(cap, prop);
                var t = MeasureTrial(cap, manual, v, ok, rb, settleSeconds);
                trials.Add(t with { DriverAuto = DriverAuto(driverName, out var dv), DriverValue = dv });
            }

            manual.Frame.Dispose();
        }
        finally
        {
            CaptureHelpers.Set(cap, Prop.Exposure, BaseExposure);
            CaptureHelpers.Set(cap, prop, initial);
            CaptureHelpers.Set(cap, Prop.AutoExposure, ManualExposure);
            CaptureHelpers.Set(cap, Prop.Exposure, BaseExposure);
        }

        var real = trials.Skip(1).ToList();
        var driverSeesAuto = real.Any(t => t.DriverAuto == true);
        var changes = real.Any(t => t.Changed.Count > 0);
        var follows = real.Count(t => Math.Abs(t.ReadBack - t.Requested) < 0.01) * 2 >= real.Count;
        var autoValues = real.Where(t => t.DriverAuto == true).Select(t => t.Requested.ToString(CultureInfo.InvariantCulture));
        var manualValues = real.Where(t => t.DriverAuto == false).Select(t => t.Requested.ToString(CultureInfo.InvariantCulture));
        var visible = name != "AutoFocus";
        var verdict = changes || driverSeesAuto ? "works" : ChangeDetector.Verdict(true, follows, changes, visible);
        return new ControlResult
        {
            Name = name,
            PropertyId = prop,
            Initial = initial,
            Conditions = "start from manual (first trial is the manual reference); values applied in order without resetting",
            Trials = trials,
            ReadBackFollows = follows,
            ImageChanges = changes,
            Verdict = verdict,
            Notes = $"Driver auto flag on after: [{string.Join(", ", autoValues)}]; off after: [{string.Join(", ", manualValues)}].",
        };
    }

    private bool? DriverAuto(string driverName, out int? value)
    {
        value = null;
        try
        {
            var c = DirectShowDevices.ReadControls(_dshowIndex).FirstOrDefault(c => c.Name == driverName);
            value = c?.Value;
            return c?.IsAuto;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidCastException or ArgumentException)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- exposure

    private (ExposureSweepResult, DarkLook?) ProbeExposure()
    {
        using var session = CameraSession.Open(_index, Api, _ct);
        var cap = session.Capture;
        SetMode(cap, 3840, 2160);
        session.Remember(Prop.AutoExposure);
        session.Remember(Prop.Exposure);
        session.Remember(Prop.Gain);
        var gainDriver = _driverControls.FirstOrDefault(c => c.Name == "Gain");
        var gain = gainDriver?.Default ?? 100;
        CaptureHelpers.Set(cap, Prop.AutoExposure, ManualExposure);
        CaptureHelpers.Set(cap, Prop.Gain, gain);

        double[] values = _options.Quick
            ? [-13, -10, -8, -6, -4, -3, -2, -1, 0, 1]
            : [-13, -12, -11, -10, -9, -8, -7, -6, -5, -4, -3, -2, -1, 0, 1, 2];
        var steps = new List<ExposureStep>();
        using var frame = new Mat();
        Rect? region = null;
        foreach (var v in values)
        {
            _ct.ThrowIfCancellationRequested();
            CaptureHelpers.Set(cap, Prop.Exposure, v);
            var rb = CaptureHelpers.Get(cap, Prop.Exposure);
            var expect = ExposureAnalysis.Log2ToSeconds(Math.Min(v, 2));
            CaptureHelpers.SettleStable(cap, TimeSpan.FromSeconds(Math.Max(1.0, 2.5 * expect)), 3, TimeSpan.FromSeconds(6 + (8 * expect)), _ct);
            var timing = CaptureHelpers.Measure(cap, TimeSpan.FromSeconds(Math.Max(_options.Quick ? 2 : 3, 4.5 * expect)), 4, TimeSpan.FromSeconds(25), _ct, frame);
            if (frame.Empty())
            {
                steps.Add(new ExposureStep { Requested = v, ReadBack = rb, Timing = timing });
                continue;
            }

            var stats = FrameStats.Measure(frame);
            region ??= BrightRegion.Choose([frame]);
            using var roi = new Mat(frame, region.Value);
            using var gray = new Mat();
            Cv2.CvtColor(roi, gray, ColorConversionCodes.BGR2GRAY);
            steps.Add(new ExposureStep
            {
                Requested = v,
                ReadBack = rb,
                Timing = timing,
                Mean = Math.Round(stats.Mean, 2),
                RegionMean = Math.Round(Cv2.Mean(gray)[0], 2),
                SaturatedFraction = Math.Round(stats.SaturatedFraction, 5),
            });
            Log($"  exp {v,3} (rb {rb,6:0.##}): interval {timing.MedianIntervalMs,7:0.0} ms ({timing.MeasuredFps,5:0.00} fps)  mean {stats.Mean,6:0.0}  sat {stats.SaturatedFraction:0.0000}");
            if (v == 0 && _saveExtraSamples)
            {
                SaveSample(frame, $"desk-exp0-gain{gain}-{Tag}-{frame.Width}x{frame.Height}.jpg");
            }
        }

        var sweep = new ExposureSweepResult
        {
            Width = frame.Empty() ? 0 : frame.Width,
            Height = frame.Empty() ? 0 : frame.Height,
            FourCC = CaptureHelpers.CurrentFourCC(cap),
            Gain = gain,
            Steps = steps,
            Analysis = ExposureAnalysis.Analyse(steps),
        };

        // Longest exposure at the highest gain that still leaves some of the room dark.
        DarkLook? dark = null;
        var gains = new[] { gainDriver?.Max ?? 255, gain, gainDriver?.Min ?? 0 }.Distinct();
        CaptureHelpers.Set(cap, Prop.Exposure, 0);
        foreach (var g in gains)
        {
            CaptureHelpers.Set(cap, Prop.Gain, g);
            CaptureHelpers.SettleStable(cap, TimeSpan.FromSeconds(2.5), 3, TimeSpan.FromSeconds(12), _ct);
            using var a = new Mat();
            using var b = new Mat();
            if (!CaptureHelpers.ReadFrame(cap, a, _ct) || !CaptureHelpers.ReadFrame(cap, b, _ct))
            {
                break;
            }

            dark = DarkLookAnalysis.Measure(a, b, CaptureHelpers.Get(cap, Prop.Exposure), g);
            Log($"  long exposure look (exp 0, gain {g}): dark fraction {dark.DarkPixelFraction:0.00}, dark mean {dark.DarkMean:0.0}, temporal σ {dark.TemporalNoise:0.00}, hot candidates {dark.HotPixelCandidates}");
            if (dark.DarkPixelFraction >= 0.05)
            {
                break;
            }
        }

        return (sweep, dark);
    }

    // ---------------------------------------------------------------- helpers

    private void SaveSample(Mat frame, string name)
    {
        if (_samples.Count >= 5)
        {
            return;
        }

        Cv2.ImWrite(Path.Combine(_samplesDir, name), frame, [new ImageEncodingParam(ImwriteFlags.JpegQuality, 85)]);
        _samples.Add(name);
    }

    private void Log(string message) => Console.WriteLine($"[{Tag}] {message}");
}
