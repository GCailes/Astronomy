using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace SkyCam.Launcher;

/// <summary>
/// The launcher's own settings, in <c>%LOCALAPPDATA%\SkyCam\launcher-settings.json</c> (written with the defaults on
/// first run, so there is a file to edit).
/// </summary>
internal sealed record LauncherSettings
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public static string DefaultPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkyCam", "launcher-settings.json");

    /// <summary>
    /// The command line the Recorder button passes to SkyCam.Recorder, e.g. <c>--schedule on --lat 52.5 --lon -1.5</c>.
    /// Empty: record now, until Ctrl+C (see <c>SkyCam.Recorder --help</c>).
    /// </summary>
    public string RecorderArguments { get; init; } = "";

    /// <summary>
    /// Optional exe paths by project name (e.g. <c>"SkyCam.Viewer": "D:\\SkyCam\\SkyCam.Viewer.exe"</c>), for apps that
    /// are not next to the launcher or in their build folders.
    /// </summary>
    public Dictionary<string, string> Programs { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Where the panel was last closed, in device-independent pixels; null centres it.</summary>
    public double? Left { get; init; }

    public double? Top { get; init; }

    /// <summary>
    /// Reads the settings. <paramref name="readable"/> is false if a file exists but can't be read, so the caller
    /// doesn't overwrite a hand edit with a typo in it.
    /// </summary>
    public static LauncherSettings Load(string path, out bool readable)
    {
        readable = true;
        if (!File.Exists(path))
        {
            return new LauncherSettings();
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(path), Json) ?? new LauncherSettings();
            return loaded with
            {
                RecorderArguments = loaded.RecorderArguments ?? "",
                Programs = new Dictionary<string, string>(loaded.Programs ?? [], StringComparer.OrdinalIgnoreCase),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Trace.TraceWarning($"Could not read launcher settings from {path}: {ex.Message}");
            readable = false;
            return new LauncherSettings();
        }
    }

    /// <summary>Writes the settings; failures are logged, not thrown.</summary>
    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Could not save launcher settings to {path}: {ex.Message}");
        }
    }

    public string? ProgramFor(LaunchTarget target) => Programs.TryGetValue(target.Project, out var path) ? path : null;
}
