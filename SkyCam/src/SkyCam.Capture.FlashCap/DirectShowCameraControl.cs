using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using SkyCam.Core;

namespace SkyCam.Capture.FlashCap;

/// <summary>One driver control (IAMVideoProcAmp / IAMCameraControl): range, default, current value and auto flag.</summary>
public sealed record DriverControl(
    string Interface,
    string Name,
    int PropertyId,
    int Min,
    int Max,
    int Step,
    int Default,
    bool CanAuto,
    int Value,
    bool IsAuto);

/// <summary>
/// Exposure, gain and auto exposure through the DirectShow driver's own control interfaces
/// (<c>IAMCameraControl</c> and <c>IAMVideoProcAmp</c>), addressed by device path.
/// </summary>
/// <remarks>
/// <para>
/// FlashCap 1.13 has no public camera-control API (its control code is internal), so controls go straight to
/// the driver. Measured on the 4K fisheye (Phase 5): this works <b>while FlashCap is streaming</b> (the control
/// interfaces are bound on a separate filter instance, which the driver allows), so settings change live without
/// reopening the stream; and the driver keeps them after the stream closes. OpenCV can't do the same, because it
/// can't open a device that FlashCap is already streaming.
/// </para>
/// <para>
/// Read-back is the driver's own: unlike OpenCV under DSHOW it includes the auto-exposure flag. While auto
/// exposure is on, <see cref="ReadBack"/> reports <see cref="CameraSettings.Exposure"/> as unknown (null),
/// because the value the driver returns then is not known to be what it is actually using.
/// </para>
/// <para>Calls bind the filter afresh each time (a few milliseconds) and run on the calling thread, which must be MTA
/// (any thread-pool thread); <see cref="FlashCapWebcamSource"/> takes care of that.</para>
/// </remarks>
public sealed class DirectShowCameraControl
{
    private const int FlagAuto = 1;
    private const int FlagManual = 2;
    private const int ExposureId = 4; // CameraControl_Exposure
    private const int GainId = 9;     // VideoProcAmp_Gain

    private static readonly Guid SystemDeviceEnum = new("62BE5D10-60EB-11d0-BD3B-00A0C911CE86");
    private static readonly Guid VideoInputDeviceCategory = new("860BB310-5D01-11d0-BD3B-00A0C911CE86");
    private static readonly Guid PropertyBagIid = new("55272A00-42CB-11CE-8135-00AA004BB851");
    private static readonly Guid BaseFilterIid = new("56A86895-0AD4-11CE-B03A-0020AF0BA770");

    private static readonly (string Name, int Id)[] ProcAmpProperties =
    [
        ("Brightness", 0), ("Contrast", 1), ("Hue", 2), ("Saturation", 3), ("Sharpness", 4), ("Gamma", 5),
        ("ColorEnable", 6), ("WhiteBalance", 7), ("BacklightCompensation", 8), ("Gain", 9),
    ];

    private static readonly (string Name, int Id)[] CameraControlProperties =
    [
        ("Pan", 0), ("Tilt", 1), ("Roll", 2), ("Zoom", 3), ("Exposure", 4), ("Iris", 5), ("Focus", 6),
    ];

    public DirectShowCameraControl(string devicePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        DevicePath = devicePath;
    }

    public string DevicePath { get; }

    /// <summary>DirectShow video devices in enumeration order (the order OpenCV's DSHOW indexes and FlashCap use).</summary>
    public static IReadOnlyList<(int Index, string Name, string? DevicePath)> ListDevices()
    {
        var result = new List<(int, string, string?)>();
        foreach (var (index, moniker) in EnumerateMonikers())
        {
            try
            {
                var (name, path) = ReadNames(moniker);
                result.Add((index, name ?? $"(device {index})", path));
            }
            finally
            {
                Marshal.ReleaseComObject(moniker);
            }
        }

        return result;
    }

    /// <summary>Exposure and gain ranges, from the driver.</summary>
    public (ValueRange? Exposure, ValueRange? Gain) ReadRanges()
    {
        var controls = Snapshot();
        static ValueRange? Range(DriverControl? c) => c is null ? null : new ValueRange(c.Min, c.Max, c.Step);
        return (
            Range(controls.FirstOrDefault(c => c.Interface == "IAMCameraControl" && c.PropertyId == ExposureId)),
            Range(controls.FirstOrDefault(c => c.Interface == "IAMVideoProcAmp" && c.PropertyId == GainId)));
    }

    /// <summary>Applies the non-null exposure, auto-exposure and gain in <paramref name="requested"/>; returns the read-back.</summary>
    public CameraSettings Apply(CameraSettings requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        var failures = new List<string>();
        WithFilter(filter =>
        {
            if (filter is IAMCameraControl cam && (requested.AutoExposure is not null || requested.Exposure is not null))
            {
                cam.Get(ExposureId, out var current, out var flags);
                var auto = requested.AutoExposure ?? (requested.Exposure is null && (flags & FlagAuto) != 0);
                var value = requested.Exposure is { } e ? (int)Math.Round(e) : current;
                var hr = cam.Set(ExposureId, value, auto ? FlagAuto : FlagManual);
                if (hr != 0)
                {
                    failures.Add($"exposure (0x{hr:X8})");
                }
            }

            if (filter is IAMVideoProcAmp amp && requested.Gain is { } gain)
            {
                var hr = amp.Set(GainId, (int)Math.Round(gain), FlagManual);
                if (hr != 0)
                {
                    failures.Add($"gain (0x{hr:X8})");
                }
            }
        });

        if (failures.Count > 0)
        {
            throw new InvalidOperationException($"The driver refused: {string.Join(", ", failures)}.");
        }

        return ReadBack();
    }

    /// <summary>The driver's current exposure, auto flag and gain. Exposure is null (unknown) while auto is on.</summary>
    public CameraSettings ReadBack()
    {
        bool? auto = null;
        double? exposure = null;
        double? gain = null;
        WithFilter(filter =>
        {
            if (filter is IAMCameraControl cam && cam.Get(ExposureId, out var value, out var flags) == 0)
            {
                auto = (flags & FlagAuto) != 0;
                exposure = auto == true ? null : value;
            }

            if (filter is IAMVideoProcAmp amp && amp.Get(GainId, out var g, out _) == 0)
            {
                gain = g;
            }
        });

        return new CameraSettings { AutoExposure = auto, Exposure = exposure, Gain = gain };
    }

    /// <summary>Every control the driver exposes, with its value and auto flag (to put back later with <see cref="Restore"/>).</summary>
    public IReadOnlyList<DriverControl> Snapshot()
    {
        var controls = new List<DriverControl>();
        WithFilter(filter =>
        {
            if (filter is IAMVideoProcAmp amp)
            {
                foreach (var (name, id) in ProcAmpProperties)
                {
                    if (amp.GetRange(id, out var min, out var max, out var step, out var def, out var caps) == 0 &&
                        amp.Get(id, out var value, out var flags) == 0)
                    {
                        controls.Add(new DriverControl("IAMVideoProcAmp", name, id, min, max, step, def, (caps & FlagAuto) != 0, value, (flags & FlagAuto) != 0));
                    }
                }
            }

            if (filter is IAMCameraControl cam)
            {
                foreach (var (name, id) in CameraControlProperties)
                {
                    if (cam.GetRange(id, out var min, out var max, out var step, out var def, out var caps) == 0 &&
                        cam.Get(id, out var value, out var flags) == 0)
                    {
                        controls.Add(new DriverControl("IAMCameraControl", name, id, min, max, step, def, (caps & FlagAuto) != 0, value, (flags & FlagAuto) != 0));
                    }
                }
            }
        });
        return controls;
    }

    /// <summary>Writes a <see cref="Snapshot"/> back. Returns the controls that failed, and those that now differ.</summary>
    public IReadOnlyList<string> Restore(IEnumerable<DriverControl> snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var saved = snapshot.ToList();
        var problems = new List<string>();
        WithFilter(filter =>
        {
            // Values first, then the auto flags, so an auto control isn't switched back to manual by a later write.
            foreach (var c in saved.OrderBy(c => c.IsAuto))
            {
                var flags = c.IsAuto ? FlagAuto : FlagManual;
                var hr = c.Interface switch
                {
                    "IAMVideoProcAmp" when filter is IAMVideoProcAmp amp => amp.Set(c.PropertyId, c.Value, flags),
                    "IAMCameraControl" when filter is IAMCameraControl cam => cam.Set(c.PropertyId, c.Value, flags),
                    _ => -1,
                };
                if (hr != 0)
                {
                    problems.Add($"{c.Name}: set failed (0x{hr:X8})");
                }
            }
        });

        var now = Snapshot();
        foreach (var s in saved)
        {
            var n = now.FirstOrDefault(c => c.Interface == s.Interface && c.PropertyId == s.PropertyId);
            if (n is null || n.IsAuto != s.IsAuto || (!s.IsAuto && n.Value != s.Value))
            {
                problems.Add($"{s.Name}: was {s.Value}{(s.IsAuto ? " auto" : "")}, now {(n is null ? "missing" : $"{n.Value}{(n.IsAuto ? " auto" : "")}")}");
            }
        }

        return problems;
    }

    private void WithFilter(Action<object> action)
    {
        foreach (var (_, moniker) in EnumerateMonikers())
        {
            try
            {
                var (_, path) = ReadNames(moniker);
                if (!string.Equals(path, DevicePath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var iid = BaseFilterIid;
                moniker.BindToObject(null!, null!, ref iid, out var filter);
                try
                {
                    action(filter);
                }
                finally
                {
                    Marshal.ReleaseComObject(filter);
                }

                return;
            }
            finally
            {
                Marshal.ReleaseComObject(moniker);
            }
        }

        throw new IOException($"The camera is not connected ({DevicePath}).");
    }

    private static IEnumerable<(int Index, IMoniker Moniker)> EnumerateMonikers()
    {
        var type = Type.GetTypeFromCLSID(SystemDeviceEnum, throwOnError: true)!;
        var devEnum = (ICreateDevEnum)Activator.CreateInstance(type)!;
        try
        {
            var category = VideoInputDeviceCategory;
            if (devEnum.CreateClassEnumerator(ref category, out var enumMoniker, 0) != 0 || enumMoniker is null)
            {
                yield break;
            }

            try
            {
                var buffer = new IMoniker[1];
                var index = 0;
                while (enumMoniker.Next(1, buffer, IntPtr.Zero) == 0)
                {
                    yield return (index++, buffer[0]);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumMoniker);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(devEnum);
        }
    }

    private static (string? Name, string? Path) ReadNames(IMoniker moniker)
    {
        var iid = PropertyBagIid;
        moniker.BindToStorage(null!, null!, ref iid, out var bagObject);
        var bag = (IPropertyBag)bagObject;
        try
        {
            return (Read(bag, "FriendlyName"), Read(bag, "DevicePath"));
        }
        finally
        {
            Marshal.ReleaseComObject(bag);
        }

        static string? Read(IPropertyBag bag, string name) =>
            bag.Read(name, out var value, IntPtr.Zero) == 0 ? value as string : null;
    }

    [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICreateDevEnum
    {
        [PreserveSig]
        int CreateClassEnumerator(ref Guid clsidDeviceClass, out IEnumMoniker? enumMoniker, int flags);
    }

    [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyBag
    {
        [PreserveSig]
        int Read([MarshalAs(UnmanagedType.LPWStr)] string propName, out object? value, IntPtr errorLog);

        [PreserveSig]
        int Write([MarshalAs(UnmanagedType.LPWStr)] string propName, ref object value);
    }

    [ComImport, Guid("C6E13360-30AC-11d0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAMVideoProcAmp
    {
        [PreserveSig]
        int GetRange(int property, out int min, out int max, out int step, out int defaultValue, out int capsFlags);

        [PreserveSig]
        int Set(int property, int value, int flags);

        [PreserveSig]
        int Get(int property, out int value, out int flags);
    }

    [ComImport, Guid("C6E13370-30AC-11d0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAMCameraControl
    {
        [PreserveSig]
        int GetRange(int property, out int min, out int max, out int step, out int defaultValue, out int capsFlags);

        [PreserveSig]
        int Set(int property, int value, int flags);

        [PreserveSig]
        int Get(int property, out int value, out int flags);
    }
}
