using Microsoft.Win32;

namespace SkyCam.App.Services;

public interface IFileDialogService
{
    /// <summary>Returns the chosen file, or null if cancelled.</summary>
    string? PickFile(string title, string filter);

    /// <summary>Returns the chosen folder, or null if cancelled.</summary>
    string? PickFolder(string title);
}

public sealed class WpfFileDialogService : IFileDialogService
{
    public string? PickFile(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? PickFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
}
