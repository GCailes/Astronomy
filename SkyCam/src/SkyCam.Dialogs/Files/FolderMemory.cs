using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace SkyCam.Dialogs.Files;

/// <summary>
/// Remembers the last folder each app used in its file and folder dialogs, in
/// <c>%LOCALAPPDATA%\SkyCam\dialog-folders.json</c>, so the next dialog opens there (as the Windows dialogs do).
/// An explicit InitialDirectory still wins. Failures are logged, never thrown.
/// </summary>
internal static class FolderMemory
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string DefaultPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkyCam", "dialog-folders.json");

    /// <summary>"SkyCam.Viewer|folder": one memory per app and per kind (files or folders).</summary>
    public static string KeyFor(FileBrowserMode mode) =>
        $"{Assembly.GetEntryAssembly()?.GetName().Name ?? "SkyCam"}|{(mode == FileBrowserMode.Folder ? "folder" : "files")}";

    public static string? Recall(string key, string? path = null)
    {
        var folder = Load(path ?? DefaultPath).GetValueOrDefault(key);
        return folder is not null && Directory.Exists(folder) ? folder : null;
    }

    public static void Remember(string key, string folder, string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            var all = Load(path);
            all[key] = folder;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(all, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Could not save dialog folders to {path}: {ex.Message}");
        }
    }

    private static Dictionary<string, string> Load(string path)
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path), Json) ?? []
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning($"Could not read dialog folders from {path}: {ex.Message}");
            return [];
        }
    }
}
