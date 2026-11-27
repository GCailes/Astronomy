using System.Diagnostics;
using System.IO;
using SkyCam.Dialogs.Files;

namespace SkyCam.Viewer.Services;

/// <summary>Folder picking and opening folders in Explorer, behind an interface so the view model stays testable.</summary>
public interface IShellService
{
    /// <summary>Returns the chosen folder, or null if cancelled.</summary>
    string? PickFolder(string title, string? initial);

    void OpenFolder(string folder);
}

public sealed class WpfShellService : IShellService
{
    public string? PickFolder(string title, string? initial)
    {
        var dialog = new ThemedFolderDialog { Title = title };
        if (initial is not null && Directory.Exists(initial))
        {
            dialog.InitialDirectory = initial;
        }

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    public void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }
}
