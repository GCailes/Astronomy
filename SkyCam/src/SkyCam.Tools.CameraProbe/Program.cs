using System.Reflection;
using System.Runtime.InteropServices;
using OpenCvSharp;
using SkyCam.Capture.FlashCap.Devices;
using SkyCam.Core;
using SkyCam.Core.Devices;
using SkyCam.Tools.CameraProbe.Devices;
using SkyCam.Tools.CameraProbe.Model;
using SkyCam.Tools.CameraProbe.Probing;
using SkyCam.Tools.CameraProbe.Reporting;

Console.OutputEncoding = System.Text.Encoding.UTF8;
ProbeOptions options;
try
{
    options = ProbeOptions.Parse(args);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine(ProbeOptions.Usage);
    return 2;
}

if (options.Command == ProbeCommand.Help)
{
    Console.WriteLine(ProbeOptions.Usage);
    return 0;
}

if (options.Command == ProbeCommand.Reanalyse)
{
    var path = Path.GetFullPath(options.OutPath);
    var saved = ReportJson.Deserialize(File.ReadAllText(path));
    saved = saved with
    {
        Backends = [.. saved.Backends.Select(b => b.ExposureSweep is { } s
            ? b with { ExposureSweep = s with { Analysis = SkyCam.Tools.CameraProbe.Analysis.ExposureAnalysis.Analyse(s.Steps) } }
            : b)],
    };
    File.WriteAllText(path, ReportJson.Serialize(saved));
    File.WriteAllText(Path.ChangeExtension(path, ".md"), SummaryWriter.Write(saved));
    Console.WriteLine($"Re-analysed {path}");
    return 0;
}

Console.WriteLine($"SkyCam CameraProbe - OpenCV {Cv2.GetVersionString()}");
// The same enumeration the App's camera picker and SkyCam.Recorder --list-devices use.
var dshow = new DirectShowCameraEnumerator().List();

if (options.Command == ProbeCommand.Restore)
{
    // Puts back the driver settings a probe found, e.g. after another app (SkyCam.App) changed them.
    var saved = ReportJson.Deserialize(File.ReadAllText(Path.GetFullPath(options.OutPath)));
    var target = dshow.FirstOrDefault(d => DeviceMap.InstanceKey(d.DevicePath) == DeviceMap.InstanceKey(saved.Device.DevicePath));
    if (target is null)
    {
        Console.Error.WriteLine($"{saved.Device.Name} is not connected.");
        return 1;
    }

    var restore = new RestoreGuard(target.Index, saved.DriverControls);
    restore.Restore();
    var diffs = restore.Verify();
    Console.WriteLine(diffs.Count == 0 ? "Driver settings now match the file." : $"Still different: {string.Join("; ", diffs)}");
    return diffs.Count == 0 && restore.Failures.Count == 0 ? 0 : 1;
}

if (options.Command == ProbeCommand.List)
{
    foreach (var line in CameraDeviceCatalog.Describe(dshow))
    {
        Console.WriteLine(line);
    }

    // Cross-check: the probe's own DirectShow walk is the order OpenCV's DSHOW backend uses.
    var walk = DirectShowDevices.List();
    var sameOrder = walk.Count == dshow.Count
        && walk.Zip(dshow).All(p => DeviceMap.InstanceKey(p.First.DevicePath) == p.Second.Id);
    Console.WriteLine(sameOrder
        ? "Index check: FlashCap's order matches the DirectShow (OpenCV DSHOW) order."
        : "Index check: FlashCap's order DIFFERS from the DirectShow walk: " +
          string.Join(", ", walk.Select(w => $"{w.Index}={w.Name}")));
    return sameOrder ? 0 : 1;
}

var (device, deviceError) = ResolveDevice(options, dshow);
if (device is null)
{
    Console.Error.WriteLine(deviceError ?? "Couldn't pick a device; use --device <index|name>.");
    foreach (var line in CameraDeviceCatalog.Describe(dshow))
    {
        Console.Error.WriteLine($"  {line}");
    }

    return 1;
}

var msmfIndex = device.MsmfIndex;
var advertised = DirectShowDevices.ReadFormats(device.Index);
var driverControls = DirectShowDevices.ReadControls(device.Index);
var guard = new RestoreGuard(device.Index, driverControls);

var outPath = Path.GetFullPath(options.OutPath);
var samplesDir = Path.GetFullPath(options.SamplesDir ?? Path.Combine(Path.GetDirectoryName(outPath)!, "samples"));
Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
Directory.CreateDirectory(samplesDir);

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    if (!cts.IsCancellationRequested)
    {
        e.Cancel = true; // let the probe unwind and restore
        Console.WriteLine("Ctrl+C: stopping and restoring the camera settings...");
        cts.Cancel();
    }
};

// Closing the console window (CTRL_CLOSE) gives a few seconds: restore straight away.
using var onClose = PosixSignalRegistration.Create(PosixSignal.SIGHUP, _ => guard.Restore());
using var onTerm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, _ => guard.Restore());

Console.WriteLine($"Device: {device.Name} (DSHOW {device.Index}, MSMF {(msmfIndex?.ToString() ?? "not found")})");
var report = new CapabilitiesReport
{
    ToolVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString(),
    OpenCvVersion = Cv2.GetVersionString(),
    StartedUtc = DateTimeOffset.UtcNow,
    Quick = options.Quick,
    SceneNotes = options.SceneNotes,
    Device = new DeviceInfo { Name = device.Name, DevicePath = device.DevicePath, DShowIndex = device.Index, MsmfIndex = msmfIndex },
    AdvertisedFormats = advertised,
    DriverControls = driverControls,
};

var notes = new List<string>();
var backends = new List<BackendReport>();
var exitCode = 0;
try
{
    var first = true;
    foreach (var backend in options.Backends)
    {
        var index = backend == CaptureBackend.DShow ? device.Index : msmfIndex;
        if (index is null)
        {
            notes.Add($"{backend}: device not found in that backend's list.");
            continue;
        }

        try
        {
            var prober = new BackendProber(options, backend, index.Value, device.Index, advertised, driverControls, samplesDir, first, cts.Token);
            BackendReport Checkpoint(BackendReport partial)
            {
                Save(report with { Backends = [.. backends, partial], Notes = [.. notes, "partial report (probe still running)"] });
                return partial;
            }

            backends.Add(prober.Run(Checkpoint));
        }
        finally
        {
            guard.Restore();
        }

        first = false;
    }
}
catch (OperationCanceledException)
{
    notes.Add("Cancelled with Ctrl+C; results are partial.");
    exitCode = 130;
}
catch (Exception ex)
{
    notes.Add($"Stopped by {ex.GetType().Name}: {ex.Message}");
    Console.Error.WriteLine(ex);
    exitCode = 1;
}
finally
{
    guard.Restore();
}

var leftovers = guard.Verify();
if (leftovers.Count > 0)
{
    notes.Add($"After restore the driver differs: {string.Join("; ", leftovers)}");
}

report = report with
{
    FinishedUtc = DateTimeOffset.UtcNow,
    Backends = backends,
    RestoreFailures = [.. guard.Failures, .. leftovers],
    Notes = notes,
};
Save(report);
Console.WriteLine($"Wrote {outPath} and {Path.ChangeExtension(outPath, ".md")}");
return exitCode;

void Save(CapabilitiesReport r)
{
    File.WriteAllText(outPath, ReportJson.Serialize(r));
    File.WriteAllText(Path.ChangeExtension(outPath, ".md"), SummaryWriter.Write(r));
}

static (CameraDevice? Device, string? Error) ResolveDevice(ProbeOptions options, IReadOnlyList<CameraDevice> devices)
{
    if (options.Device is { } spec)
    {
        var found = CameraDeviceCatalog.Find(devices, spec);
        return (found.Device, found.Error);
    }

    var fourK = devices.Where(d => DirectShowDevices.ReadFormats(d.Index).Any(f => f.Width >= 3840)).ToList();
    return fourK.Count == 1 ? (fourK[0], null) : (null, "Couldn't pick a device (not exactly one 4K camera); use --device <index|name>.");
}
