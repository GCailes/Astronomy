using System.Windows;
using SkyCam.Core.Processes;
using SkyCam.Presentation;
using SkyCam.Presentation.Theming;

namespace SkyCam.Launcher;

/// <summary>Composition root: one copy only, the shared theme, then the panel.</summary>
/// <remarks>Command line: <c>--Theme Light|Dark|NightVision</c> (this run only).</remarks>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!SingleInstanceApp.Claim(this, SkyCamApps.Launcher))
        {
            Shutdown();
            return;
        }

        ThemeManager.Instance.Initialize(this, ThemeArgument(e.Args));
        var path = LauncherSettings.DefaultPath;
        var settings = LauncherSettings.Load(path, out var readable);
        var window = new MainWindow(settings, readable ? path : null);
        MainWindow = window;
        window.Show();
    }

    private static string? ThemeArgument(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--Theme", StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }
}
