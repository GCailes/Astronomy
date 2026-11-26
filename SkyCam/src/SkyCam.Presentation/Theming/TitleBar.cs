using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace SkyCam.Presentation.Theming;

/// <summary>
/// Colours the OS-drawn title bar through DWM: dark mode for Dark and Night vision (Windows 10 20H1+), and on
/// Windows 11 an explicit caption, caption-text and border colour (black with red text for Night vision).
/// Older Windows ignores what it does not support; nothing here throws.
/// </summary>
internal static class TitleBar
{
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;
    private const int DwmwaColorDefault = unchecked((int)0xFFFFFFFF);

    /// <summary>Windows 11 (build 22000) added the caption, text and border colour attributes.</summary>
    private static bool SupportsCaptionColors => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    public static void Apply(Window window, AppTheme theme, Color caption, Color text, Color border)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            return;
        }

        try
        {
            var dark = theme == AppTheme.Light ? 0 : 1;
            if (Set(hwnd, DwmwaUseImmersiveDarkMode, dark) != 0)
            {
                Set(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, dark);
            }

            if (SupportsCaptionColors)
            {
                var custom = theme != AppTheme.Light;
                Set(hwnd, DwmwaCaptionColor, custom ? ColorRef(caption) : DwmwaColorDefault);
                Set(hwnd, DwmwaTextColor, theme == AppTheme.NightVision ? ColorRef(text) : DwmwaColorDefault);
                Set(hwnd, DwmwaBorderColor, custom ? ColorRef(border) : DwmwaColorDefault);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Trace.TraceWarning($"Title bar colours unavailable: {ex.Message}");
        }
    }

    /// <summary>COLORREF is 0x00BBGGRR.</summary>
    private static int ColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

    private static int Set(IntPtr hwnd, int attribute, int value) => DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
