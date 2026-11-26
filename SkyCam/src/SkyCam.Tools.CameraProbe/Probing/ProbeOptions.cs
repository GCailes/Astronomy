using System.Globalization;
using SkyCam.Core;

namespace SkyCam.Tools.CameraProbe.Probing;

public enum ProbeCommand
{
    Probe,
    List,
    Reanalyse,
    Restore,
    Help,
}

public sealed record ProbeOptions
{
    public ProbeCommand Command { get; init; } = ProbeCommand.Probe;

    /// <summary>A DirectShow index, or a (part of a) device name. Null picks the only 3840-wide camera if there is one.</summary>
    public string? Device { get; init; }

    public IReadOnlyList<CaptureBackend> Backends { get; init; } = [CaptureBackend.DShow, CaptureBackend.Msmf];

    public string OutPath { get; init; } = "camera-capabilities.json";

    /// <summary>Folder for sample frames; defaults to the output file's folder.</summary>
    public string? SamplesDir { get; init; }

    public bool Quick { get; init; }

    public bool SkipModes { get; init; }

    public bool SkipControls { get; init; }

    public bool SkipExposure { get; init; }

    public string? SceneNotes { get; init; }

    public const string Usage = """
        SkyCam CameraProbe – measures what a webcam can really do.

        Usage:
          CameraProbe list
          CameraProbe reanalyse --out <file.json>   (recompute the analysis and summary from saved data)
          CameraProbe restore --out <file.json>     (put the driver controls back to the values saved in the file)
          CameraProbe [--device <index|name>] [--backend dshow|msmf|both] [--out <file.json>]
                      [--samples <dir>] [--quick] [--skip-modes] [--skip-controls] [--skip-exposure]
                      [--scene "<description>"]

          --device    DirectShow index or part of the device name (default: the camera that accepts 3840x2160).
          --backend   Which OpenCV backend(s) to probe (default: both).
          --out       Where to write camera-capabilities.json; a .md summary is written next to it.
          --quick     Fewer modes, shorter timing windows and fewer exposure steps.

        Every control the probe touches is restored on exit, including Ctrl+C.
        """;

    public static ProbeOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var o = new ProbeOptions();
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            switch (a.ToLowerInvariant())
            {
                case "restore":
                    o = o with { Command = ProbeCommand.Restore };
                    break;
                case "reanalyse":
                    o = o with { Command = ProbeCommand.Reanalyse };
                    break;
                case "list":
                case "--list":
                    o = o with { Command = ProbeCommand.List };
                    break;
                case "probe":
                    break;
                case "-h":
                case "--help":
                case "help":
                    o = o with { Command = ProbeCommand.Help };
                    break;
                case "--device":
                    o = o with { Device = Value(args, ref i, a) };
                    break;
                case "--backend":
                    o = o with { Backends = ParseBackends(Value(args, ref i, a)) };
                    break;
                case "--out":
                    o = o with { OutPath = Value(args, ref i, a) };
                    break;
                case "--samples":
                    o = o with { SamplesDir = Value(args, ref i, a) };
                    break;
                case "--scene":
                    o = o with { SceneNotes = Value(args, ref i, a) };
                    break;
                case "--quick":
                    o = o with { Quick = true };
                    break;
                case "--skip-modes":
                    o = o with { SkipModes = true };
                    break;
                case "--skip-controls":
                    o = o with { SkipControls = true };
                    break;
                case "--skip-exposure":
                    o = o with { SkipExposure = true };
                    break;
                default:
                    throw new ArgumentException($"Unknown argument '{a}'.");
            }
        }

        return o;
    }

    public static IReadOnlyList<CaptureBackend> ParseBackends(string value) => value.ToLowerInvariant() switch
    {
        "dshow" => [CaptureBackend.DShow],
        "msmf" => [CaptureBackend.Msmf],
        "both" => [CaptureBackend.DShow, CaptureBackend.Msmf],
        _ => throw new ArgumentException($"Unknown backend '{value}' (use dshow, msmf or both)."),
    };

    /// <summary>The DirectShow index if <see cref="Device"/> is a number.</summary>
    public int? DeviceIndex =>
        int.TryParse(Device, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : null;

    private static string Value(IReadOnlyList<string> args, ref int i, string name)
    {
        if (i + 1 >= args.Count)
        {
            throw new ArgumentException($"{name} needs a value.");
        }

        return args[++i];
    }
}
