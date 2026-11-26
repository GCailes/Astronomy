namespace SkyCam.Core.Sources;

/// <summary>A UI-independent description of which frame source to create.</summary>
public abstract record SourceRequest;

/// <summary>A webcam, by device index and backend, with the settings to request when opening it.</summary>
public sealed record WebcamSourceRequest(int DeviceIndex, CaptureBackend Backend, CameraSettings Requested) : SourceRequest;

public sealed record ReplaySourceRequest(ReplayOptions Options) : SourceRequest;

/// <summary>Creates frame sources. Implemented in the composition root, which knows every capture library.</summary>
public interface IFrameSourceFactory
{
    IFrameSource Create(SourceRequest request);
}

/// <summary>Frames from the separate Simulator app, over its link channel.</summary>
public sealed record SimulatorSourceRequest(string Channel) : SourceRequest;

/// <summary>
/// A webcam through FlashCap in MJPEG mode, delivering the camera's own JPEG bytes (passthrough). The device is
/// chosen by DirectShow index when given, otherwise by name.
/// </summary>
public sealed record FlashCapSourceRequest(string? DeviceName, int? DeviceIndex, int Width, int Height, double? FramesPerSecond = null) : SourceRequest;
