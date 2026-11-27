using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using SkyCam.Dialogs.Messages;

namespace SkyCam.App.Services;

/// <summary>
/// Last line of defence: logs exceptions nothing else handled to <c>%LOCALAPPDATA%\SkyCam\logs</c> and, for those on
/// the UI thread, shows an error instead of letting the app close. Bugs still need fixing at their source; this only
/// keeps a night's recording session alive and leaves a record of what went wrong.
/// </summary>
public static class CrashLog
{
    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkyCam", "logs");

    private static readonly Lock Gate = new();

    public static void Install(Application app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
    }

    /// <summary>Appends an entry to today's log file and returns its path (null if it could not be written).</summary>
    public static string? Write(string kind, object exception, string? folder = null)
    {
        folder ??= Folder;
        var now = DateTimeOffset.Now;
        var entry = new StringBuilder()
            .Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture))
            .Append("  ").Append(kind).AppendLine()
            .AppendLine(exception.ToString())
            .AppendLine()
            .ToString();
        Trace.TraceError($"{kind}: {exception}");
        try
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"skycam-app_{now:yyyyMMdd}.log");
            lock (Gate)
            {
                File.AppendAllText(path, entry, new UTF8Encoding(false));
            }

            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceError($"Could not write the crash log: {ex.Message}");
            return null;
        }
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var path = Write("Unhandled exception on the UI thread", e.Exception);

        // Keep running: the app records unattended, and one failed command should not end the night.
        e.Handled = true;
        // Themed, so a night-vision session is not hit with a white box; falls back to the Windows one if that fails.
        ThemedMessageBox.ShowSafely(
            Application.Current?.MainWindow,
            $"Something went wrong: {e.Exception.Message}\n\nSkyCam is still running." + (path is null ? string.Empty : $"\n\nDetails: {path}"),
            "SkyCam",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Write("Unobserved task exception", e.Exception);
        e.SetObserved();
    }

    // Off the UI thread the runtime cannot be stopped from exiting; record why it did.
    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e) =>
        Write(e.IsTerminating ? "Unhandled exception (terminating)" : "Unhandled exception", e.ExceptionObject);
}
