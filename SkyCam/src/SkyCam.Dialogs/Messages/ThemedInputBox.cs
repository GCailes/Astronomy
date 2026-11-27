using System.Windows;

namespace SkyCam.Dialogs.Messages;

/// <summary>Asks for one line of text in a themed dialog. Call on the UI thread.</summary>
public static class ThemedInputBox
{
    /// <summary>
    /// Shows <paramref name="prompt"/> with a text box; returns the text on OK, or null on Cancel.
    /// <paramref name="validate"/> returns a problem to show (and keeps the dialog open), or null if the text is fine.
    /// </summary>
    public static string? Show(Window? owner, string prompt, string caption, string initial = "", Func<string, string?>? validate = null)
    {
        var window = new InputWindow(prompt ?? string.Empty, caption ?? string.Empty, initial ?? string.Empty, validate);
        return DialogHost.ShowModal(window, owner) == true ? window.Value : null;
    }
}
