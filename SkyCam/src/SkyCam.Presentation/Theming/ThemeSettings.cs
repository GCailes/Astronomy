using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace SkyCam.Presentation.Theming;

/// <summary>
/// The theme choice shared by App, Viewer and Simulator, kept in <c>%LOCALAPPDATA%\SkyCam\theme-settings.json</c>,
/// so an app opened at night starts in night vision rather than flashing a bright window.
/// </summary>
public sealed record ThemeSettings
{
    /// <summary>The darkest the night-vision controls and text may be dimmed to.</summary>
    public const double MinUiBrightness = 0.2;

    /// <summary>The darkest the night-vision image may be dimmed to.</summary>
    public const double MinImageBrightness = 0.05;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public static string DefaultPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkyCam", "theme-settings.json");

    public AppTheme Theme { get; init; } = ThemeRegistry.Default;

    /// <summary>Night vision: brightness of controls and text, <see cref="MinUiBrightness"/> to 1.</summary>
    public double UiBrightness { get; init; } = 1.0;

    /// <summary>Night vision: brightness of the sky image, <see cref="MinImageBrightness"/> to 1.</summary>
    public double ImageBrightness { get; init; } = 1.0;

    /// <summary>The same settings with out-of-range values pulled into range.</summary>
    public ThemeSettings Normalized() => this with
    {
        Theme = Theme is not null && ThemeRegistry.All.Contains(Theme) ? Theme : ThemeRegistry.Default,
        UiBrightness = ClampOrDefault(UiBrightness, MinUiBrightness),
        ImageBrightness = ClampOrDefault(ImageBrightness, MinImageBrightness),
    };

    /// <summary>Reads the settings, or returns the defaults (Dark) if the file is missing or unreadable.</summary>
    public static ThemeSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            return File.Exists(path)
                ? (JsonSerializer.Deserialize<ThemeSettings>(File.ReadAllText(path), Json) ?? new ThemeSettings()).Normalized()
                : new ThemeSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Trace.TraceWarning($"Could not read theme settings from {path}: {ex.Message}");
            return new ThemeSettings();
        }
    }

    /// <summary>Writes the settings; failures are logged, not thrown (a theme is not worth crashing for).</summary>
    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(Normalized(), Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Could not save theme settings to {path}: {ex.Message}");
        }
    }

    /// <summary>
    /// Parses a theme name from the command line: a theme's id or name in any case, spaces and hyphens ignored
    /// (Light, Dark, NightVision, "Night vision"), or an alias (Night, Red). See <see cref="ThemeRegistry"/>.
    /// </summary>
    public static bool TryParseTheme(string? text, out AppTheme theme) => ThemeRegistry.TryFind(text, out theme);

    private static double ClampOrDefault(double value, double min) =>
        double.IsFinite(value) ? Math.Clamp(value, min, 1.0) : 1.0;
}
