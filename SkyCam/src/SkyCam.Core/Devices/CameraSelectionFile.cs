using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SkyCam.Core.Devices;

/// <summary>
/// The camera last chosen in SkyCam.App, kept in <c>%LOCALAPPDATA%\SkyCam\camera-selection.json</c> by id and name
/// (not just index, which changes when cameras are plugged in or removed).
/// </summary>
public static class CameraSelectionFile
{
    // Relaxed escaping keeps device ids readable ("&amp;" stays "&amp;", not "&"); the file is never served to a browser.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string DefaultPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkyCam", "camera-selection.json");

    /// <summary>The saved selection, or null if there is none or the file can't be read.</summary>
    public static CameraSelection? Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var saved = JsonSerializer.Deserialize<CameraSelection>(File.ReadAllText(path), Json);
            return saved is { Id: null, Name: null, Index: null } ? null : saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Trace.TraceWarning($"Could not read the camera selection from {path}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Writes the selection; failures are logged, not thrown.</summary>
    public static void Save(CameraSelection selection, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(selection);
        path ??= DefaultPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(selection, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Could not save the camera selection to {path}: {ex.Message}");
        }
    }
}
