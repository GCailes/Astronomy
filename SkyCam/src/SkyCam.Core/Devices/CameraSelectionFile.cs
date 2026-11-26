using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SkyCam.Core.Devices;

/// <summary>
/// What SkyCam.App remembers about cameras: the one last chosen, the capture method, and the resolution chosen
/// for each camera (keyed by <see cref="CameraModeList.PreferenceKey"/>).
/// </summary>
public sealed record CameraPreferences
{
    public static CameraPreferences Empty { get; } = new();

    public CameraSelection? Selection { get; init; }

    /// <summary>The capture method's name (SkyCam.App's <c>CaptureMethod</c>), or null for the default.</summary>
    public string? CaptureMethod { get; init; }

    public IReadOnlyDictionary<string, CameraMode> Modes { get; init; } = new Dictionary<string, CameraMode>();

    public CameraMode? ModeFor(string key) => Modes.TryGetValue(key, out var mode) ? mode : null;

    public CameraPreferences WithMode(string key, CameraMode mode) =>
        this with { Modes = new Dictionary<string, CameraMode>(Modes, StringComparer.Ordinal) { [key] = mode } };
}

/// <summary>
/// The camera choices made in SkyCam.App, kept in <c>%LOCALAPPDATA%\SkyCam\camera-selection.json</c>: the camera by
/// id and name (not just index, which changes when cameras are plugged in or removed), the capture method and
/// each camera's resolution.
/// </summary>
public static class CameraSelectionFile
{
    // Relaxed escaping keeps device ids readable ("&" stays "&", not "&"); the file is never served to a browser.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public static string DefaultPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkyCam", "camera-selection.json");

    /// <summary>The saved selection, or null if there is none or the file can't be read.</summary>
    public static CameraSelection? Load(string? path = null) => LoadPreferences(path).Selection;

    /// <summary>Writes the selection, keeping the rest of the file; failures are logged, not thrown.</summary>
    public static void Save(CameraSelection selection, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(selection);
        SavePreferences(LoadPreferences(path) with { Selection = selection }, path);
    }

    /// <summary>Everything saved; <see cref="CameraPreferences.Empty"/> if there is no file or it can't be read.</summary>
    public static CameraPreferences LoadPreferences(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (!File.Exists(path))
            {
                return CameraPreferences.Empty;
            }

            var saved = JsonSerializer.Deserialize<FileContents>(File.ReadAllText(path), Json);
            if (saved is null)
            {
                return CameraPreferences.Empty;
            }

            var selection = saved is { Id: null, Name: null, Index: null } ? null : new CameraSelection(saved.Id, saved.Name, saved.Index);
            var modes = (saved.Modes ?? [])
                .Where(kv => kv.Value is { Width: > 0, Height: > 0 })
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            return new CameraPreferences { Selection = selection, CaptureMethod = saved.CaptureMethod, Modes = modes };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Trace.TraceWarning($"Could not read the camera selection from {path}: {ex.Message}");
            return CameraPreferences.Empty;
        }
    }

    /// <summary>Writes everything; failures are logged, not thrown.</summary>
    public static void SavePreferences(CameraPreferences preferences, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        path ??= DefaultPath;
        try
        {
            var contents = new FileContents
            {
                Id = preferences.Selection?.Id,
                Name = preferences.Selection?.Name,
                Index = preferences.Selection?.Index,
                CaptureMethod = preferences.CaptureMethod,
                Modes = preferences.Modes.Count == 0 ? null : new Dictionary<string, CameraMode>(preferences.Modes, StringComparer.Ordinal),
            };
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(contents, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Could not save the camera selection to {path}: {ex.Message}");
        }
    }

    /// <summary>The file's shape; the selection's fields stay at the top level, as in earlier versions.</summary>
    private sealed record FileContents
    {
        public string? Id { get; init; }

        public string? Name { get; init; }

        public int? Index { get; init; }

        public string? CaptureMethod { get; init; }

        public Dictionary<string, CameraMode>? Modes { get; init; }
    }
}
