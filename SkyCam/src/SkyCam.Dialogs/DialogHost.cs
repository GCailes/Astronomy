using System.Windows;
using SkyCam.Presentation.Theming;

namespace SkyCam.Dialogs;

/// <summary>Shared plumbing for the themed dialog windows: theming, owner, and showing them modally.</summary>
internal static class DialogHost
{
    /// <summary>
    /// Themes <paramref name="dialog"/> (theme colours, title bar, night-vision caption and hotkeys, all following
    /// later theme switches) and stops it from becoming the application's main window. Call after InitializeComponent.
    /// </summary>
    public static void Prepare(Window dialog)
    {
        // WPF makes the first window it sees the main window. A dialog shown before the app's own window (a bad
        // command line message, say) must not take that role, or closing it would end an OnMainWindowClose app.
        if (Application.Current is { } app && ReferenceEquals(app.MainWindow, dialog))
        {
            app.MainWindow = null;
        }

        ThemeManager.Instance.Attach(dialog);
    }

    /// <summary>
    /// Shows <paramref name="dialog"/> modally over <paramref name="owner"/> (default: the app's active window),
    /// centred on it, or on the screen when there is no owner. The app is kept from shutting down while a dialog
    /// is the only window open.
    /// </summary>
    public static bool? ShowModal(Window dialog, Window? owner)
    {
        owner ??= ActiveWindow(dialog);
        if (owner is not null && !ReferenceEquals(owner, dialog) && owner.IsVisible)
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            dialog.ShowInTaskbar = false;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.ShowInTaskbar = true;
        }

        var app = Application.Current;
        ShutdownMode? restore = null;
        if (app is not null && app.ShutdownMode != ShutdownMode.OnExplicitShutdown && dialog.Owner is null)
        {
            restore = app.ShutdownMode;
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }

        try
        {
            return dialog.ShowDialog();
        }
        finally
        {
            if (restore is { } mode && app is not null)
            {
                app.ShutdownMode = mode;
            }
        }
    }

    private static Window? ActiveWindow(Window dialog)
    {
        if (Application.Current is not { } app)
        {
            return null;
        }

        Window? fallback = null;
        foreach (Window window in app.Windows)
        {
            if (ReferenceEquals(window, dialog) || !window.IsVisible)
            {
                continue;
            }

            if (window.IsActive)
            {
                return window;
            }

            fallback ??= app.MainWindow is { IsVisible: true } main && !ReferenceEquals(main, dialog) ? main : window;
        }

        return fallback;
    }
}
