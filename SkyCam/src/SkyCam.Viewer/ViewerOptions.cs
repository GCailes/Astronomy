using System.IO;
using System.Text.Json;
using SkyCam.Presentation.Theming;

namespace SkyCam.Viewer;

/// <summary>Command-line options: <c>--Root &lt;path&gt; --Session &lt;path&gt; --Output &lt;path&gt; --Follow true --Theme NightVision</c>.</summary>
public sealed record ViewerOptions
{
    public string? Root { get; init; }

    /// <summary>A session sidecar (<c>recording_*.json</c>), its CSV, or a folder of frames to open at start.</summary>
    public string? Session { get; init; }

    /// <summary>Where exports and composites are saved.</summary>
    public string? Output { get; init; }

    /// <summary>Start following the newest session under the root.</summary>
    public bool Follow { get; init; }

    /// <summary>Light, Dark or NightVision for this run (the saved choice is used otherwise).</summary>
    public string? Theme { get; init; }

    public static ViewerOptions Parse(IReadOnlyList<string> args)
    {
        var o = new ViewerOptions();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            string? inline = null;
            var eq = arg.IndexOf('=', StringComparison.Ordinal);
            if (arg.StartsWith("--", StringComparison.Ordinal) && eq > 0)
            {
                inline = arg[(eq + 1)..];
                arg = arg[..eq];
            }

            string Next() => inline ?? (i + 1 < args.Count ? args[++i] : throw new ArgumentException($"{arg} needs a value."));

            switch (arg.ToLowerInvariant())
            {
                case "--root":
                    o = o with { Root = Next() };
                    break;
                case "--session":
                    o = o with { Session = Next() };
                    break;
                case "--output":
                    o = o with { Output = Next() };
                    break;
                case "--follow":
                    o = o with
                    {
                        Follow = Next().ToLowerInvariant() switch
                        {
                            "true" or "on" or "yes" or "1" => true,
                            "false" or "off" or "no" or "0" => false,
                            _ => throw new ArgumentException("--Follow needs true or false."),
                        },
                    };
                    break;
                case "--theme":
                    var theme = Next();
                    o = ThemeSettings.TryParseTheme(theme, out _)
                        ? o with { Theme = theme }
                        : throw new ArgumentException("--Theme needs Light, Dark or NightVision.");
                    break;
                default:
                    throw new ArgumentException($"Unknown option '{arg}'. Use --Root, --Session, --Output, --Follow or --Theme.");
            }
        }

        return o;
    }
}

/// <summary>What the viewer remembers between runs (<c>%LOCALAPPDATA%\SkyCam\viewer-settings.json</c>).</summary>
public sealed record ViewerSettings
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string DefaultRoot { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "SkyCam", "recordings");

    public static string DefaultOutput { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "SkyCam", "exports");

    public static string FilePath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkyCam", "viewer-settings.json");

    public string Root { get; init; } = DefaultRoot;

    public string Output { get; init; } = DefaultOutput;

    public string? Speed { get; init; }

    public static ViewerSettings Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<ViewerSettings>(File.ReadAllText(FilePath), Json) ?? new ViewerSettings()
                : new ViewerSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new ViewerSettings();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"Could not save viewer settings: {ex.Message}");
        }
    }
}
