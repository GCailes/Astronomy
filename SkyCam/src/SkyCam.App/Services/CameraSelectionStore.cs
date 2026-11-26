using SkyCam.Core.Devices;

namespace SkyCam.App.Services;

/// <summary>Remembers the chosen camera, capture method and each camera's resolution between runs.</summary>
public interface ICameraSelectionStore
{
    CameraPreferences Load();

    void Save(CameraPreferences preferences);
}

/// <summary>Keeps the choices in <see cref="CameraSelectionFile.DefaultPath"/>.</summary>
public sealed class CameraSelectionStore : ICameraSelectionStore
{
    public CameraPreferences Load() => CameraSelectionFile.LoadPreferences();

    public void Save(CameraPreferences preferences) => CameraSelectionFile.SavePreferences(preferences);
}
