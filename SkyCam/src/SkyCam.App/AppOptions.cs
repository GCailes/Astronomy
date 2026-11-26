using SkyCam.App.ViewModels;
using SkyCam.Core;

namespace SkyCam.App;

/// <summary>
/// Optional start-up settings, bound from configuration (command line: <c>--Replay &lt;path&gt; --Speed 10 --AutoStart true</c>,
/// <c>--Source Simulator --AutoStart true</c>, or <c>--Source FlashCap --Record true --RecordRoot D:\SkyCam --AutoStart true</c>; add <c>--Theme NightVision</c> for a theme).
/// </summary>
public sealed class AppOptions
{
    public string? Replay { get; set; }

    public double? Speed { get; set; }

    public int? Device { get; set; }

    public CaptureBackend? Backend { get; set; }

    /// <summary>Which source to select: Webcam, FlashCap, Replay or Simulator.</summary>
    public SourceKind? Source { get; set; }

    /// <summary>The Simulator link channel (default "default").</summary>
    public string? Channel { get; set; }

    /// <summary>FlashCap device name, or a DirectShow index (default "HD USB CAMERA").</summary>
    public string? FlashCapDevice { get; set; }

    /// <summary>Turn recording on at start-up (it records whenever the source runs).</summary>
    public bool Record { get; set; }

    /// <summary>Recordings root (default %USERPROFILE%\SkyCam\recordings).</summary>
    public string? RecordRoot { get; set; }

    /// <summary>Frames per second to record (default 0 = every frame; decimating leaves gaps).</summary>
    public double? RecordFps { get; set; }

    /// <summary>Recording stops when free space drops below this (default 20 GB).</summary>
    public double? MinFreeGb { get; set; }

    /// <summary>Light, Dark or NightVision for this run (the saved choice is used otherwise).</summary>
    public string? Theme { get; set; }

    /// <summary>Start the chosen source as soon as the window opens.</summary>
    public bool AutoStart { get; set; }
}
