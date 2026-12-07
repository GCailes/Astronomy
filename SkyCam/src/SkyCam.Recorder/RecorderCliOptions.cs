using System.Globalization;
using SkyCam.Core;
using SkyCam.Core.Astronomy;
using SkyCam.Core.Devices;

namespace SkyCam.Recorder;

/// <summary>Command-line options for the unattended recorder.</summary>
internal sealed record RecorderCliOptions
{
    public const string Usage = """
        SkyCam.Recorder - records the camera's own MJPEG frames (FlashCap passthrough) to disk, unattended.

        Usage: SkyCam.Recorder [options]          (Ctrl+C stops cleanly; one copy at a time: a second
                                                   brings the first forward and exits with code 4; it
                                                   won't start while Live view runs: exit code 5)
               SkyCam.Recorder --list-devices      (or --list)

          --device <index|name>    DirectShow index (as --list-devices shows), or a name: exact,
                                   "HD USB CAMERA #2" for a second camera of that name, or part
                                   of one (default: the camera with the largest MJPEG mode)
          --size <WxH>             MJPEG mode size (default 3840x2160)
          --mode-fps <n>           the mode's nominal rate (default: the fastest)
          --exposure <n|auto>      driver units: 0 = 0.47 s (longest), -1 = 0.21 s, ... -13; default: leave as is
          --gain <n>               0..255; default: leave as is
          --fps <n>                frames per second to keep (default 0 = every frame the camera delivers;
                                   decimating leaves gaps between kept frames)
          --root <folder>          recordings root (default %USERPROFILE%\SkyCam\recordings)
          --min-free-gb <n>        stop when the disk has less free (default 20)
          --schedule on|off        record only while the Sun is below --sun-altitude (default off)
          --lat <deg> --lon <deg>  site, east positive (default 52.5, -1.5)
          --sun-altitude <deg>     default -12 (nautical dusk to dawn)
          --duration <time>        stop after e.g. 90s, 2m, 8h (default: until Ctrl+C)
          --restore-settings       put back the driver settings found at start when exiting
          --status-seconds <n>     status line interval (default 10)
        """;

    public bool List { get; init; }

    public bool Help { get; init; }

    public string? DeviceName { get; init; }

    public int? DeviceIndex { get; init; }

    /// <summary>The --device value to look up (index or name), or null for the default camera.</summary>
    public string? DeviceSpec => DeviceIndex?.ToString(CultureInfo.InvariantCulture) ?? DeviceName;

    public int Width { get; init; } = 3840;

    public int Height { get; init; } = 2160;

    public double? ModeFps { get; init; }

    public bool? AutoExposure { get; init; }

    public double? Exposure { get; init; }

    public double? Gain { get; init; }

    public double TargetFps { get; init; }

    public string Root { get; init; } = DefaultRoot;

    public double MinFreeGb { get; init; } = 20;

    public bool Schedule { get; init; }

    public double Latitude { get; init; } = 52.5;

    public double Longitude { get; init; } = -1.5;

    public double SunAltitude { get; init; } = SunPosition.NauticalTwilightDeg;

    public TimeSpan? Duration { get; init; }

    public bool RestoreSettings { get; init; }

    public TimeSpan StatusInterval { get; init; } = TimeSpan.FromSeconds(10);

    public static string DefaultRoot { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "SkyCam", "recordings");

    /// <summary>The camera settings to apply at start, or null to leave the driver as it is.</summary>
    public CameraSettings? InitialCamera => AutoExposure is null && Exposure is null && Gain is null
        ? null
        : new CameraSettings { AutoExposure = AutoExposure, Exposure = Exposure, Gain = Gain };

    public static RecorderCliOptions Parse(IReadOnlyList<string> args)
    {
        var o = new RecorderCliOptions();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            string Next() => i + 1 < args.Count ? args[++i] : throw new ArgumentException($"{arg} needs a value.");
            double Number() => double.TryParse(Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                ? v
                : throw new ArgumentException($"{arg} needs a number.");

            switch (arg.ToLowerInvariant())
            {
                case "--help" or "-h" or "-?":
                    o = o with { Help = true };
                    break;
                case "--list" or "--list-devices":
                    o = o with { List = true };
                    break;
                case "--device":
                    var d = Next();
                    o = CameraDeviceCatalog.TryParseIndex(d, out var index)
                        ? o with { DeviceIndex = index, DeviceName = null }
                        : o with { DeviceName = d, DeviceIndex = null };
                    break;
                case "--size":
                    var parts = Next().Split('x', 'X');
                    if (parts.Length != 2
                        || !int.TryParse(parts[0], CultureInfo.InvariantCulture, out var w)
                        || !int.TryParse(parts[1], CultureInfo.InvariantCulture, out var h))
                    {
                        throw new ArgumentException("--size needs WIDTHxHEIGHT, e.g. 3840x2160.");
                    }

                    o = o with { Width = w, Height = h };
                    break;
                case "--mode-fps":
                    o = o with { ModeFps = Number() };
                    break;
                case "--exposure":
                    var e = Next();
                    if (e.Equals("auto", StringComparison.OrdinalIgnoreCase))
                    {
                        o = o with { AutoExposure = true, Exposure = null };
                    }
                    else if (double.TryParse(e, NumberStyles.Float, CultureInfo.InvariantCulture, out var ev))
                    {
                        o = o with { AutoExposure = false, Exposure = ev };
                    }
                    else
                    {
                        throw new ArgumentException("--exposure needs a number or 'auto'.");
                    }

                    break;
                case "--gain":
                    o = o with { Gain = Number() };
                    break;
                case "--fps":
                    o = o with { TargetFps = Number() };
                    break;
                case "--root":
                    o = o with { Root = Next() };
                    break;
                case "--min-free-gb":
                    o = o with { MinFreeGb = Number() };
                    break;
                case "--schedule":
                    o = o with
                    {
                        Schedule = Next().ToLowerInvariant() switch
                        {
                            "on" or "true" or "yes" => true,
                            "off" or "false" or "no" => false,
                            _ => throw new ArgumentException("--schedule needs on or off."),
                        },
                    };
                    break;
                case "--lat":
                    o = o with { Latitude = Number() };
                    break;
                case "--lon":
                    o = o with { Longitude = Number() };
                    break;
                case "--sun-altitude":
                    o = o with { SunAltitude = Number() };
                    break;
                case "--duration":
                    o = o with { Duration = ParseDuration(Next()) };
                    break;
                case "--restore-settings":
                    o = o with { RestoreSettings = true };
                    break;
                case "--status-seconds":
                    o = o with { StatusInterval = TimeSpan.FromSeconds(Math.Max(1, Number())) };
                    break;
                default:
                    throw new ArgumentException($"Unknown option '{arg}'.");
            }
        }

        return o;
    }

    /// <summary>Parses 90, 90s, 2m, 1.5h or a TimeSpan such as 00:02:00.</summary>
    public static TimeSpan ParseDuration(string text)
    {
        text = text.Trim();
        if (text.Contains(':', StringComparison.Ordinal) && TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var span))
        {
            return span;
        }

        var unit = text.Length > 0 ? char.ToLowerInvariant(text[^1]) : ' ';
        var number = char.IsLetter(unit) ? text[..^1] : text;
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value <= 0)
        {
            throw new ArgumentException($"Can't read the duration '{text}'; use e.g. 90s, 2m or 8h.");
        }

        return unit switch
        {
            'h' => TimeSpan.FromHours(value),
            'm' => TimeSpan.FromMinutes(value),
            _ => TimeSpan.FromSeconds(value),
        };
    }
}
