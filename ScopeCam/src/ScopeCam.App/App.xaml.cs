using System.Windows;
using ScopeCam.App.ViewModels;
using SkyCam.Capture.FlashCap.Devices;
using SkyCam.Presentation;
using SkyCam.Presentation.Theming;

namespace ScopeCam.App;

/// <summary>Starts ScopeCam: one copy only, the shared SkyCam theme, then the main window.</summary>
/// <remarks>
/// Command line (all optional): <c>--Theme NightVision</c> (or Light, Dark) for this run only; <c>--AutoStart</c>
/// starts both cameras as soon as the window opens; <c>--Settings &lt;file&gt;</c> uses another settings file
/// (for testing).
/// </remarks>
public partial class App : Application
{
    /// <summary>The single-instance name (letters and digits only).</summary>
    public const string InstanceName = "ScopeCam";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!SingleInstanceApp.Claim(this, InstanceName))
        {
            Shutdown();
            return;
        }

        // The same theme file as the SkyCam apps, so night vision switches them all together.
        ThemeManager.Instance.Initialize(this, Value(e.Args, "Theme"));

        var viewModel = new MainViewModel(new DirectShowCameraEnumerator(), SynchronizationContext.Current!, Value(e.Args, "Settings"));
        var window = new MainWindow(viewModel, autoStart: Flag(e.Args, "AutoStart"));
        MainWindow = window;
        window.Show();
    }

    /// <summary>The value after <c>--name</c> (or <c>/name</c>), or null.</summary>
    private static string? Value(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (Is(args[i], name))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    /// <summary>True for <c>--name</c> alone or <c>--name true</c>.</summary>
    private static bool Flag(string[] args, string name)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (Is(args[i], name))
            {
                return i + 1 >= args.Length || !bool.TryParse(args[i + 1], out var value) || value;
            }
        }

        return false;
    }

    private static bool Is(string arg, string name) => arg.TrimStart('-', '/').Equals(name, StringComparison.OrdinalIgnoreCase);
}
