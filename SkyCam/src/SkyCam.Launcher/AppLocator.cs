using System.IO;

namespace SkyCam.Launcher;

/// <summary>Finds an app's exe: a path from the settings, next to the launcher, or in the app's own build folder.</summary>
internal static class AppLocator
{
    private const string LauncherProject = "SkyCam.Launcher";

    /// <summary>
    /// The places looked in, in order: <paramref name="configured"/> (from launcher-settings.json) if given; the
    /// launcher's own folder (all apps published together); a sub-folder named after the project (e.g.
    /// SkyCam.Viewer\SkyCam.Viewer.exe beside the launcher); and, when run from a build, the same configuration and
    /// framework folder of the app's project, e.g. src\SkyCam.Viewer\bin\Debug\net10.0-windows for a launcher in
    /// src\SkyCam.Launcher\bin\Debug\net10.0-windows.
    /// </summary>
    public static IReadOnlyList<string> Candidates(LaunchTarget target, string launcherFolder, string? configured)
    {
        ArgumentNullException.ThrowIfNull(target);
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(configured))
        {
            candidates.Add(Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured)));
            return candidates; // a configured path is meant: don't quietly start a different copy
        }

        var folder = Path.GetFullPath(launcherFolder);
        candidates.Add(Path.Combine(folder, target.ExeName));
        candidates.Add(Path.Combine(folder, target.Project, target.ExeName));
        var parts = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var index = Array.FindLastIndex(parts, p => p.Equals(LauncherProject, StringComparison.OrdinalIgnoreCase));
        if (index > 0)
        {
            parts[index] = target.Project;
            candidates.Add(Path.Combine(string.Join(Path.DirectorySeparatorChar, parts), target.ExeName));
        }

        return candidates;
    }

    /// <summary>
    /// The apps installed on this machine, in panel order: each target whose exe is found (see <see cref="Find"/>).
    /// An app that isn't there gets no button.
    /// </summary>
    public static IReadOnlyList<LaunchTarget> Present(IEnumerable<LaunchTarget> targets, string launcherFolder, LauncherSettings settings, Func<string, bool>? exists = null) =>
        targets.Where(t => Find(t, launcherFolder, settings.ProgramFor(t), exists) is not null).ToList();

    /// <summary>The first candidate that exists, or null.</summary>
    public static string? Find(LaunchTarget target, string launcherFolder, string? configured, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        return Candidates(target, launcherFolder, configured).FirstOrDefault(exists);
    }
}
