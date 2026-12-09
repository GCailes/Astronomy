using SkyCam.App.ViewModels;
using SkyCam.Core;

namespace SkyCam.App;

/// <summary>
/// Optional start-up settings, bound from configuration (command line: <c>--Replay &lt;path&gt; --Speed 10 --AutoStart true</c>,
/// <c>--Source Simulator --AutoStart true</c>, or <c>--Source Camera --Record true --RecordRoot D:\SkyCam --AutoStart true</c>; add <c>--Theme NightVision</c> for a theme).
/// </summary>
public sealed class AppOptions
{
    public string? Replay { get; set; }

    public double? Speed { get; set; }

    /// <summary>The camera for this run: a DirectShow index (<c>--Device 1</c>) or a name or part of one (<c>--Device "HD USB CAMERA"</c>).</summary>
    public string? Device { get; set; }

    /// <summary>Older OpenCV backend option: <c>--Backend Msmf</c> picks the OpenCV - Media Foundation capture method, <c>DShow</c> OpenCV - DirectShow.</summary>
    public CaptureBackend? Backend { get; set; }

    /// <summary>Camera, Replay or Simulator. The older Webcam (OpenCV) and FlashCap (Standard) still work; see <see cref="StartupSource.From"/>.</summary>
    public string? Source { get; set; }

    /// <summary>Standard, OpenCvDirectShow or OpenCvMediaFoundation, for this run.</summary>
    public CaptureMethod? CaptureMethod { get; set; }

    /// <summary>With <see cref="Height"/>: the camera mode nearest this size, for this run.</summary>
    public int? Width { get; set; }

    public int? Height { get; set; }

    /// <summary>The Simulator link channel (default "default").</summary>
    public string? Channel { get; set; }

    /// <summary>Older spelling of <see cref="Device"/> (a name or index); <see cref="Device"/> wins when both are given.</summary>
    public string? FlashCapDevice { get; set; }

    /// <summary>Turn recording on at start-up (it records whenever the source runs).</summary>
    public bool Record { get; set; }

    /// <summary>Recordings root (default %USERPROFILE%\SkyCam\recordings).</summary>
    public string? RecordRoot { get; set; }

    /// <summary>Frames per second to record (default 0 = every frame; decimating leaves gaps).</summary>
    public double? RecordFps { get; set; }

    /// <summary>Recording stops when free space drops below this (default 20 GB).</summary>
    public double? MinFreeGb { get; set; }

    /// <summary><c>--Schedule true</c>: record only while the Sun is below <see cref="SunAltitude"/> (this run only).</summary>
    public bool? Schedule { get; set; }

    /// <summary>Site latitude, degrees north (this run only).</summary>
    public double? Latitude { get; set; }

    /// <summary>Site longitude, degrees east; west is negative (this run only).</summary>
    public double? Longitude { get; set; }

    /// <summary>The Sun's altitude in degrees below which recording runs (default −12).</summary>
    public double? SunAltitude { get; set; }

    /// <summary>Light, Dark or NightVision for this run (the saved choice is used otherwise).</summary>
    public string? Theme { get; set; }

    /// <summary>
    /// Open in the quiet view (just the clock and status, no picture). Recording switches to it anyway; <c>--Quiet false</c>
    /// keeps the picture.
    /// </summary>
    public bool? Quiet { get; set; }

    /// <summary>Start the chosen source as soon as the window opens.</summary>
    public bool AutoStart { get; set; }
}
