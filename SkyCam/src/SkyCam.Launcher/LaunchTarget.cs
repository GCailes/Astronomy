using SkyCam.Core.Processes;

namespace SkyCam.Launcher;

/// <summary>One button on the launcher: an app it starts, or brings forward if it is already running.</summary>
/// <param name="Label">The button's text.</param>
/// <param name="Description">The button's tooltip.</param>
/// <param name="Project">The app's project and exe name, e.g. SkyCam.Viewer (SkyCam.Viewer.exe).</param>
/// <param name="InstanceName">Its single-instance name (<see cref="SkyCamApps"/>).</param>
/// <param name="IsConsole">A console program: started in a console window of its own.</param>
internal sealed record LaunchTarget(string Label, string Description, string Project, string InstanceName, bool IsConsole = false)
{
    /// <summary>The apps on the panel, left to right.</summary>
    public static IReadOnlyList<LaunchTarget> All { get; } =
    [
        new("Live view", "SkyCam: live camera view, settings and recording", "SkyCam.App", SkyCamApps.Live),
        new("Viewer", "Recordings viewer: browse, play, follow live, composites, export", "SkyCam.Viewer", SkyCamApps.Viewer),
        new("Simulator", "Simulated skies with ground truth, for developing detectors", "SkyCam.Simulator", SkyCamApps.Simulator),
        new("Recorder", "Unattended recorder, in a console window (options in launcher-settings.json)", "SkyCam.Recorder", SkyCamApps.Recorder, IsConsole: true),
    ];

    public string ExeName => Project + ".exe";
}
