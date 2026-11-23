using SkyCam.Core;

namespace SkyCam.App;

/// <summary>
/// Optional start-up settings, bound from configuration (command line: <c>--Replay &lt;path&gt; --Speed 10 --AutoStart true</c>).
/// </summary>
public sealed class AppOptions
{
    public string? Replay { get; set; }

    public double? Speed { get; set; }

    public int? Device { get; set; }

    public CaptureBackend? Backend { get; set; }

    /// <summary>Start the chosen source as soon as the window opens.</summary>
    public bool AutoStart { get; set; }
}
