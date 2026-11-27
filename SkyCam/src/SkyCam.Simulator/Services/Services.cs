using System.IO;
using SkyCam.Core;
using SkyCam.Dialogs.Files;
using SkyCam.Simulation;
using SkyCam.Simulation.Camera;

namespace SkyCam.Simulator.Services;

public interface IFileDialogService
{
    /// <summary>Returns the chosen file, or null if cancelled.</summary>
    string? PickFile(string title, string filter, string? initialDirectory = null);
}

/// <summary>Uses the themed file dialog, so it follows the app's theme (night vision included).</summary>
public sealed class WpfFileDialogService : IFileDialogService
{
    public string? PickFile(string title, string filter, string? initialDirectory = null)
    {
        var dialog = new ThemedOpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        if (initialDirectory is not null && Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = initialDirectory;
        }

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}

/// <summary>
/// The camera the link exposes to the main app. It forwards to the running engine's emulated camera, or to a
/// stand-by camera while nothing runs. Settings the app applies are remembered and re-applied when a new run
/// starts, so the app keeps control across restarts of the simulation.
/// </summary>
public sealed class CameraProxy : ICameraControl
{
    private readonly Lock _lock = new();
    private readonly EmulatedCamera _standby = new(CameraProfile.DefaultWebcam);
    private EmulatedCamera? _active;
    private CameraSettings? _fromApp;

    /// <summary>Raised after the main app changed the camera (argument: what was applied).</summary>
    public event EventHandler<CameraSettings>? Changed;

    public EmulatedCamera Current
    {
        get
        {
            lock (_lock)
            {
                return _active ?? _standby;
            }
        }
    }

    public CameraCapabilities Capabilities => Current.Capabilities;

    /// <summary>Switches to a run's camera (or back to stand-by with null), re-applying the app's settings.</summary>
    public void Attach(SimulationEngine? engine)
    {
        lock (_lock)
        {
            _active = engine?.Capture as EmulatedCamera;
            if (_active is not null && _fromApp is not null)
            {
                _active.Apply(_fromApp);
            }
        }
    }

    public Task<CameraSettings> ApplyAsync(CameraSettings requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        CameraSettings applied;
        lock (_lock)
        {
            _fromApp = Merge(_fromApp, requested);
            applied = (_active ?? _standby).Apply(requested);
        }

        Changed?.Invoke(this, applied);
        return Task.FromResult(applied);
    }

    public Task<CameraSettings> ReadBackAsync() => Task.FromResult(Current.Settings);

    private static CameraSettings Merge(CameraSettings? a, CameraSettings b) => a is null ? b : new CameraSettings
    {
        Width = b.Width ?? a.Width,
        Height = b.Height ?? a.Height,
        FramesPerSecond = b.FramesPerSecond ?? a.FramesPerSecond,
        FourCC = b.FourCC ?? a.FourCC,
        AutoExposure = b.AutoExposure ?? (b.Exposure is not null ? false : a.AutoExposure),
        Exposure = b.Exposure ?? a.Exposure,
        Gain = b.Gain ?? a.Gain,
    };
}
