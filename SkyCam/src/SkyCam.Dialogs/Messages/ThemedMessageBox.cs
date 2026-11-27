using System.Diagnostics;
using System.Windows;

namespace SkyCam.Dialogs.Messages;

/// <summary>
/// Themed replacement for <see cref="MessageBox"/>, with the same arguments and results. Call on the UI thread.
/// </summary>
public static class ThemedMessageBox
{
    public static MessageBoxResult Show(string text, string caption = "", MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.None) =>
        Show(null, text, caption, buttons, image, defaultResult);

    /// <summary>Shows the message over <paramref name="owner"/> (default: the app's active window).</summary>
    public static MessageBoxResult Show(Window? owner, string text, string caption = "", MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        var window = new MessageWindow(text ?? string.Empty, caption ?? string.Empty, buttons, image, defaultResult);
        DialogHost.ShowModal(window, owner);
        return window.Result;
    }

    /// <summary>
    /// Shows the themed message box, or the Windows one if that fails, for places that must never throw (such as an
    /// unhandled-exception handler, where the failure may be in the UI itself).
    /// </summary>
    public static MessageBoxResult ShowSafely(Window? owner, string text, string caption = "", MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None)
    {
        try
        {
            return Show(owner, text, caption, buttons, image);
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Themed message box failed; using the Windows one: {ex}");
            return owner is not null && owner.IsVisible
                ? MessageBox.Show(owner, text, caption, buttons, image)
                : MessageBox.Show(text, caption, buttons, image);
        }
    }

    internal static IReadOnlyList<MessageBoxResult> ButtonsFor(MessageBoxButton buttons) => buttons switch
    {
        MessageBoxButton.OKCancel => [MessageBoxResult.OK, MessageBoxResult.Cancel],
        MessageBoxButton.YesNo => [MessageBoxResult.Yes, MessageBoxResult.No],
        MessageBoxButton.YesNoCancel => [MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel],
        _ => [MessageBoxResult.OK],
    };

    /// <summary>What closing the window (Esc or the X) means: Cancel if offered, else No, else OK.</summary>
    internal static MessageBoxResult CloseResultFor(MessageBoxButton buttons) => buttons switch
    {
        MessageBoxButton.OKCancel or MessageBoxButton.YesNoCancel => MessageBoxResult.Cancel,
        MessageBoxButton.YesNo => MessageBoxResult.No,
        _ => MessageBoxResult.OK,
    };

    internal static string LabelFor(MessageBoxResult result) => result switch
    {
        MessageBoxResult.Yes => "_Yes",
        MessageBoxResult.No => "_No",
        MessageBoxResult.Cancel => "Cancel",
        _ => "OK",
    };
}
