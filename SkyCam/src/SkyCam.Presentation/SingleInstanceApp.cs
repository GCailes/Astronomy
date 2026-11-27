using System.Windows;
using SkyCam.Core.Processes;

namespace SkyCam.Presentation;

/// <summary>
/// One copy of a SkyCam WPF app at a time: a second start brings the running copy's window forward and exits.
/// </summary>
public static class SingleInstanceApp
{
    /// <summary>
    /// Claims <paramref name="name"/> (see <see cref="SkyCamApps"/>) for <paramref name="app"/>. Returns false if
    /// another copy is already running: it has been asked to come forward, and the caller should shut down at once.
    /// Call first thing in OnStartup, before any window or work.
    /// </summary>
    public static bool Claim(Application app, string name)
    {
        ArgumentNullException.ThrowIfNull(app);
        var instance = SingleInstance.TryAcquire(name);
        if (instance is null)
        {
            SingleInstance.Activate(name);
            return false;
        }

        app.Exit += (_, _) => instance.Dispose();
        instance.ListenForActivation(() => app.Dispatcher.BeginInvoke(() => BringForward(app.MainWindow)));
        return true;
    }

    /// <summary>Shows, restores (if minimised) and activates <paramref name="window"/>.</summary>
    public static void BringForward(Window? window)
    {
        if (window is null)
        {
            return;
        }

        if (!window.IsVisible)
        {
            window.Show();
        }

        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();

        // Activate alone can leave the window behind others if Windows withheld the foreground; a brief Topmost
        // raises it above them without keeping it on top.
        var topmost = window.Topmost;
        window.Topmost = true;
        window.Topmost = topmost;
        window.Focus();
    }
}
