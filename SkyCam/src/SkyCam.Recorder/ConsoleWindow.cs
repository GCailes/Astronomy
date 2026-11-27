using System.Runtime.InteropServices;

namespace SkyCam.Recorder;

/// <summary>Brings the recorder's console window forward when a second copy or the launcher asks.</summary>
internal static class ConsoleWindow
{
    private const int SwRestore = 9;

    /// <summary>
    /// Restores and activates the console window. Best effort: in Windows Terminal the window belongs to the terminal,
    /// which may bring forward its window but not the recorder's tab.
    /// </summary>
    public static void BringForward()
    {
        var window = GetConsoleWindow();
        if (window == IntPtr.Zero)
        {
            return;
        }

        if (IsIconic(window))
        {
            ShowWindow(window, SwRestore);
        }

        SetForegroundWindow(window);
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);
}
