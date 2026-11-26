using SkyCam.Tools.CameraProbe.Devices;

namespace SkyCam.Tools.CameraProbe.Probing;

/// <summary>
/// Holds the driver's control values and auto flags from before the probe touched anything, and writes them back
/// once: at the end of the run, after an exception or Ctrl+C, or when the console window is closed.
/// </summary>
internal sealed class RestoreGuard
{
    private readonly object _gate = new();
    private readonly int _dshowIndex;
    private readonly IReadOnlyList<DirectShowControl> _snapshot;
    public RestoreGuard(int dshowIndex, IReadOnlyList<DirectShowControl> snapshot)
    {
        _dshowIndex = dshowIndex;
        _snapshot = snapshot;
    }

    public IReadOnlyList<string> Failures { get; private set; } = [];

    /// <summary>Writes the snapshot back to the driver. Safe to call more than once and from a signal handler.</summary>
    public void Restore()
    {
        lock (_gate)
        {
            try
            {
                Failures = DirectShowDevices.Restore(_dshowIndex, _snapshot);
            }
            catch (Exception ex)
            {
                Failures = [$"restore failed: {ex.Message}"];
            }

            Console.WriteLine(Failures.Count == 0
                ? $"Restored {_snapshot.Count} driver controls."
                : $"Restore problems: {string.Join(", ", Failures)}");
        }
    }

    /// <summary>Checks the driver now holds the snapshot's values and flags; returns the controls that differ.</summary>
    public IReadOnlyList<string> Verify()
    {
        var now = DirectShowDevices.ReadControls(_dshowIndex);
        var diffs = new List<string>();
        foreach (var s in _snapshot)
        {
            var n = now.FirstOrDefault(c => c.Interface == s.Interface && c.PropertyId == s.PropertyId);
            if (n is null)
            {
                diffs.Add($"{s.Name}: missing");
            }
            else if (n.IsAuto != s.IsAuto || (!s.IsAuto && n.Value != s.Value))
            {
                diffs.Add($"{s.Name}: was {s.Value}{(s.IsAuto ? " auto" : "")}, now {n.Value}{(n.IsAuto ? " auto" : "")}");
            }
        }

        return diffs;
    }
}
