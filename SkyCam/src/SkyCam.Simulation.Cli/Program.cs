using System.Globalization;
using System.Text.Json;
using SkyCam.Core;
using SkyCam.Simulation.Camera;
using SkyCam.Simulation.GroundTruth;
using SkyCam.Simulation.Scenarios;
using SkyCam.Simulation.Scoring;

// skycam-sim: headless simulator runner and scorer (plan §6.5, §6.6).
return await Cli.RunAsync(args);

internal static class Cli
{
    private const string Usage = """
        skycam-sim — SkyCam simulator, headless

        Commands:
          run --scenario <file.json> --out <folder> [options]
              Renders the scenario as fast as possible, in the recorder's own format: --out is a recordings
              root, frames go to <out>\YYYY\YYYY-MM-DD\continuous and the night's logs folder gets the
              recorder's recording_<id>.json/.csv/.log plus groundtruth_<id>.jsonl (every object's times,
              pixel track and bounding box) and simulation_<id>.json (the run and the scenario).
              --layout recording|flat  flat: frames, groundtruth.jsonl and run.json all in --out
              --meteor-every <s>     add a meteor every s seconds (random place, direction, brightness)
              --meteor-jitter <s>    move each of those by up to s seconds either way (default 0)
              --min-free-gb <g>      recording layout: stop below this much free disk (default 5)
              --seed <n>             override the scenario's seed
              --start <utc>          start here instead (e.g. 2026-12-14T01:00:00Z)
              --end <utc>            end here instead
              --minutes <m>          run this many minutes from the start
              --max-frames <n>       stop after n frames
              --every <n>            write every nth frame only
              --width <w> --height <h>, --exposure <log2 s>, --gain <g>   camera overrides
              --format jpg|png       default jpg (MJPEG passthrough); png needs --layout flat

          score --truth <groundtruth.jsonl> --detections <detections.jsonl> [options]
              Matches detections (one DetectionEvent JSON per line) to ground truth and prints hits, misses
              and false positives by type.
              --time-tolerance <s>   default 1
              --track-tolerance <px> default 25
              --types <a,b>          ground-truth types that count as misses (default: all)

          profile [--out <file.json>]
              Prints (or saves) the default webcam camera profile, as a starting point for a new one.
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 1 : 0;
        }

        try
        {
            var options = ParseOptions(args.Skip(1).ToArray());
            return args[0].ToLowerInvariant() switch
            {
                "run" => await RunScenarioAsync(options),
                "score" => Score(options),
                "profile" => Profile(options),
                _ => Fail($"Unknown command '{args[0]}'.\n\n{Usage}"),
            };
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or FormatException or FileNotFoundException or InvalidDataException or InvalidOperationException or JsonException or DirectoryNotFoundException)
        {
            return Fail(ex.Message);
        }
    }

    private static async Task<int> RunScenarioAsync(Dictionary<string, string> o)
    {
        var scenario = Scenario.Load(Required(o, "scenario"));
        if (o.TryGetValue("seed", out var seed))
        {
            scenario = scenario with { Seed = ulong.Parse(seed, CultureInfo.InvariantCulture) };
        }

        if (o.TryGetValue("meteor-every", out var meteorEvery))
        {
            var interval = double.Parse(meteorEvery, CultureInfo.InvariantCulture);
            scenario = scenario with
            {
                Meteors = scenario.Meteors with
                {
                    Periodic = scenario.Meteors.Periodic is { } existing
                        ? existing with { IntervalSeconds = interval, FirstAfterSeconds = null }
                        : new PeriodicMeteors { IntervalSeconds = interval },
                },
            };
        }

        if (o.TryGetValue("meteor-jitter", out var jitter))
        {
            var periodic = scenario.Meteors.Periodic ?? throw new ArgumentException("--meteor-jitter needs --meteor-every (or meteors.periodic in the scenario).");
            scenario = scenario with { Meteors = scenario.Meteors with { Periodic = periodic with { JitterSeconds = double.Parse(jitter, CultureInfo.InvariantCulture) } } };
        }

        DateTimeOffset? start = o.TryGetValue("start", out var s) ? ParseTime(s) : null;
        DateTimeOffset? end = o.TryGetValue("end", out var e) ? ParseTime(e) : null;
        if (o.TryGetValue("minutes", out var minutes))
        {
            var from = start ?? scenario.ResolveTimes().Start;
            end = from + TimeSpan.FromMinutes(double.Parse(minutes, CultureInfo.InvariantCulture));
        }

        var camera = new CameraSettings
        {
            Width = o.TryGetValue("width", out var w) ? int.Parse(w, CultureInfo.InvariantCulture) : null,
            Height = o.TryGetValue("height", out var h) ? int.Parse(h, CultureInfo.InvariantCulture) : null,
            Exposure = o.TryGetValue("exposure", out var x) ? double.Parse(x, CultureInfo.InvariantCulture) : null,
            Gain = o.TryGetValue("gain", out var g) ? double.Parse(g, CultureInfo.InvariantCulture) : null,
        };

        var run = new HeadlessRunOptions
        {
            OutputFolder = Required(o, "out"),
            Layout = o.TryGetValue("layout", out var layout)
                ? layout.ToLowerInvariant() switch
                {
                    "recording" => OutputLayout.Recording,
                    "flat" => OutputLayout.Flat,
                    _ => throw new ArgumentException($"--layout must be recording or flat, not '{layout}'."),
                }
                : OutputLayout.Recording,
            MinFreeGb = o.TryGetValue("min-free-gb", out var minFree) ? double.Parse(minFree, CultureInfo.InvariantCulture) : 5,
            StartUtc = start,
            EndUtc = end,
            MaxFrames = o.TryGetValue("max-frames", out var max) ? long.Parse(max, CultureInfo.InvariantCulture) : null,
            Every = o.TryGetValue("every", out var every) ? int.Parse(every, CultureInfo.InvariantCulture) : 1,
            Format = o.TryGetValue("format", out var format) && format.Equals("png", StringComparison.OrdinalIgnoreCase) ? FrameFormat.Png : FrameFormat.Jpeg,
            Camera = camera == new CameraSettings() ? null : camera,
        };

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, args) =>
        {
            args.Cancel = true;
            cts.Cancel();
        };

        Console.WriteLine($"Running '{scenario.Name}' (seed {scenario.Seed}) into {Path.GetFullPath(run.OutputFolder)}");
        var progress = new Progress<HeadlessRunSummary>(p =>
            Console.Write($"\r  {p.FramesRendered} frames, {p.FramesRendered / Math.Max(p.ElapsedSeconds, 0.001):0.0} fps   "));
        var summary = await HeadlessRunner.RunAsync(scenario, run, TimeProvider.System, progress, cts.Token);
        Console.WriteLine();
        Console.WriteLine($"Done: {summary.FramesRendered} frames ({summary.FramesWritten} written), {summary.GroundTruthRecords} ground-truth objects, " +
            $"{summary.StartUtc:yyyy-MM-dd HH:mm:ss} → {summary.EndUtc:HH:mm:ss} UTC, {summary.ElapsedSeconds:0.0} s ({summary.FramesRendered / Math.Max(summary.ElapsedSeconds, 0.001):0.0} fps).");
        Console.WriteLine($"Camera: {summary.Camera}");
        Console.WriteLine($"Frames:       {summary.FramesFolder}");
        if (summary.SidecarPath is { } sidecar)
        {
            Console.WriteLine($"Session:      {sidecar}");
        }

        Console.WriteLine($"Ground truth: {summary.GroundTruthPath}");
        return 0;
    }

    private static int Score(Dictionary<string, string> o)
    {
        var truth = GroundTruthLog.ReadFile(Required(o, "truth"));
        var detections = File.ReadLines(Required(o, "detections"))
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Select(l => JsonSerializer.Deserialize<DetectionEvent>(l, GroundTruthLog.JsonOptions) ?? throw new InvalidDataException("Empty detection line."))
            .ToList();
        var options = new ScoringOptions
        {
            TimeTolerance = o.TryGetValue("time-tolerance", out var t) ? TimeSpan.FromSeconds(double.Parse(t, CultureInfo.InvariantCulture)) : TimeSpan.FromSeconds(1),
            TrackTolerancePixels = o.TryGetValue("track-tolerance", out var p) ? double.Parse(p, CultureInfo.InvariantCulture) : 25,
            TargetTypes = o.TryGetValue("types", out var types) ? types.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : null,
        };

        Console.WriteLine($"{detections.Count} detections against {truth.Count} ground-truth objects");
        Console.Write(Scorer.Score(truth, detections, options).ToText());
        return 0;
    }

    private static int Profile(Dictionary<string, string> o)
    {
        var json = CameraProfile.DefaultWebcam.ToJson();
        if (o.TryGetValue("out", out var path))
        {
            File.WriteAllText(path, json + "\n");
            Console.WriteLine($"Wrote {Path.GetFullPath(path)}");
        }
        else
        {
            Console.WriteLine(json);
        }

        return 0;
    }

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
            {
                throw new ArgumentException($"Expected '--name value', got '{args[i]}'.");
            }

            options[args[i][2..]] = args[++i];
        }

        return options;
    }

    private static string Required(Dictionary<string, string> o, string name) =>
        o.TryGetValue(name, out var value) ? value : throw new ArgumentException($"--{name} is required.");

    private static DateTimeOffset ParseTime(string s) =>
        DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }
}
