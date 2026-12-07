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

    /// <summary>
    /// Waits for a key if the recorder has a console window of its own (started from the launcher or a shortcut), so a
    /// message isn't lost when the window closes at once. Does nothing when run from a terminal or with redirected input.
    /// </summary>
    public static void PauseIfOwnWindow()
    {
        var processes = new uint[2];
        if (Console.IsInputRedirected || GetConsoleProcessList(processes, (uint)processes.Length) != 1)
        {
            return;
        }

        Console.Error.WriteLine("Press any key to close this window.");
        Console.ReadKey(intercept: true);
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleProcessList(uint[] processList, uint processCount);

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
