using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using SkyCam.Core.Processes;
using SkyCam.Dialogs.Messages;
using SkyCam.Presentation.Theming;

namespace SkyCam.Launcher;

public partial class MainWindow : Window
{
    private readonly string? _settingsPath;
    private LauncherSettings _settings;

    /// <param name="settingsPath">Where to save the panel position; null when the file couldn't be read (left alone).</param>
    internal MainWindow(LauncherSettings settings, string? settingsPath)
    {
        InitializeComponent();
        ThemeManager.Instance.Attach(this);
        _settings = settings;
        _settingsPath = settingsPath;
        RefreshTargets();
        Activated += (_, _) => RefreshTargets(); // an app installed or removed while the panel was open
        if (settings.Left is { } left && settings.Top is { } top && IsOnScreen(left, top))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
        }

        if (_settingsPath is not null && !File.Exists(_settingsPath))
        {
            _settings.Save(_settingsPath); // so there is a file to edit (recorder options, program paths)
        }
    }

    /// <summary>Shows a button only for each app present on this machine (a few file checks).</summary>
    private void RefreshTargets()
    {
        ReloadSettings();
        var present = AppLocator.Present(LaunchTarget.All, AppContext.BaseDirectory, _settings);
        if (Targets.ItemsSource is not IReadOnlyList<LaunchTarget> shown || !shown.SequenceEqual(present))
        {
            Targets.ItemsSource = present;
        }

        NoneFound.Visibility = present.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Reads the settings file again, so edits apply without restarting the panel (position kept).</summary>
    private void ReloadSettings()
    {
        if (_settingsPath is null)
        {
            return;
        }

        var current = LauncherSettings.Load(_settingsPath, out var readable);
        if (readable)
        {
            _settings = current with { Left = _settings.Left, Top = _settings.Top };
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_settingsPath is not null && WindowState == WindowState.Normal)
        {
            // Re-read first, so an edit made while the panel was open is kept.
            var current = LauncherSettings.Load(_settingsPath, out var readable);
            if (readable)
            {
                _settings = current with { Left = Left, Top = Top };
                _settings.Save(_settingsPath);
            }
        }
    }

    private void OnLaunch(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: LaunchTarget target })
        {
            return;
        }

        // Live view and the Recorder both use the camera: don't start one while the other runs (show that one instead).
        if (!SingleInstance.IsRunning(target.InstanceName) && SingleInstance.RunningConflict(target.InstanceName) is { } running)
        {
            ThemedMessageBox.ShowSafely(this, SkyCamApps.ConflictMessage(target.InstanceName, running), "SkyCam Launcher", MessageBoxButton.OK, MessageBoxImage.Warning);
            SingleInstance.Activate(running);
            return;
        }

        ReloadSettings(); // so a change to the recorder options applies without restarting the panel
        if (Launch(target, _settings) is { } problem)
        {
            ThemedMessageBox.ShowSafely(this, problem, "SkyCam Launcher", MessageBoxButton.OK, MessageBoxImage.Warning);
            RefreshTargets(); // it may have been removed since the panel last looked
        }
    }

    /// <summary>Brings the app forward if it is running, else starts it. Returns what went wrong, or null.</summary>
    private static string? Launch(LaunchTarget target, LauncherSettings settings)
    {
        if (SingleInstance.IsRunning(target.InstanceName))
        {
            SingleInstance.Activate(target.InstanceName);
            return null;
        }

        var configured = settings.ProgramFor(target);
        var exe = AppLocator.Find(target, AppContext.BaseDirectory, configured);
        if (exe is null)
        {
            var looked = string.Join(Environment.NewLine, AppLocator.Candidates(target, AppContext.BaseDirectory, configured).Select(p => "  " + p));
            return $"Can't find {target.ExeName}. Build the solution, or set its path under \"programs\" in {LauncherSettings.DefaultPath}.{Environment.NewLine}{Environment.NewLine}Looked in:{Environment.NewLine}{looked}";
        }

        try
        {
            // Shell execute gives a console program its own console window (the launcher has none).
            Process.Start(new ProcessStartInfo(exe)
            {
                Arguments = target.InstanceName == SkyCamApps.Recorder ? settings.RecorderArguments : "",
                WorkingDirectory = Path.GetDirectoryName(exe)!,
                UseShellExecute = true,
            })?.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            return $"Could not start {target.ExeName}: {ex.Message}";
        }
    }

    private static bool IsOnScreen(double left, double top) =>
        left >= SystemParameters.VirtualScreenLeft - 50
        && top >= SystemParameters.VirtualScreenTop - 10
        && left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 50
        && top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 30;
}
