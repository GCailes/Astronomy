using SkyCam.Dialogs.Files;

namespace SkyCam.App.Services;

public interface IFileDialogService
{
    /// <summary>Returns the chosen file, or null if cancelled.</summary>
    string? PickFile(string title, string filter);

    /// <summary>Returns the chosen folder, or null if cancelled.</summary>
    string? PickFolder(string title);
}

/// <summary>Uses the themed dialogs, so file and folder pickers follow the app's theme (night vision included).</summary>
public sealed class WpfFileDialogService : IFileDialogService
{
    public string? PickFile(string title, string filter)
    {
        var dialog = new ThemedOpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? PickFolder(string title)
    {
        var dialog = new ThemedFolderDialog { Title = title };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
}
