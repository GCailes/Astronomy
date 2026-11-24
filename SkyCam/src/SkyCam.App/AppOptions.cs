using SkyCam.App.ViewModels;
using SkyCam.Core;

namespace SkyCam.App;

/// <summary>
/// Optional start-up settings, bound from configuration (command line: <c>--Replay &lt;path&gt; --Speed 10 --AutoStart true</c>,
/// or <c>--Source Simulator --AutoStart true</c>).
/// </summary>
public sealed class AppOptions
{
    public string? Replay { get; set; }

    public double? Speed { get; set; }

    public int? Device { get; set; }

    public CaptureBackend? Backend { get; set; }

    /// <summary>Which source to select: Webcam, Replay or Simulator.</summary>
    public SourceKind? Source { get; set; }

    /// <summary>The Simulator link channel (default "default").</summary>
    public string? Channel { get; set; }

    /// <summary>Start the chosen source as soon as the window opens.</summary>
    public bool AutoStart { get; set; }
}
