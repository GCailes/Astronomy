using SkyCam.Core.Devices;

namespace SkyCam.App.Services;

/// <summary>Remembers the chosen camera between runs.</summary>
public interface ICameraSelectionStore
{
    CameraSelection? Load();

    void Save(CameraSelection selection);
}

/// <summary>Keeps the choice in <see cref="CameraSelectionFile.DefaultPath"/>.</summary>
public sealed class CameraSelectionStore : ICameraSelectionStore
{
    public CameraSelection? Load() => CameraSelectionFile.Load();

    public void Save(CameraSelection selection) => CameraSelectionFile.Save(selection);
}
