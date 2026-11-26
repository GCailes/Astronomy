using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace SkyCam.Tools.CameraProbe.Devices;

/// <summary>A video capture device as DirectShow lists it. <see cref="Index"/> is OpenCV's DSHOW index.</summary>
public sealed record DirectShowDevice(int Index, string Name, string? DevicePath);

/// <summary>The range, default and current value of a DirectShow control (IAMVideoProcAmp / IAMCameraControl).</summary>
public sealed record DirectShowControl(
    string Interface,
    string Name,
    int PropertyId,
    int Min,
    int Max,
    int Step,
    int Default,
    bool CanAuto,
    bool CanManual,
    int Value,
    bool IsAuto);

/// <summary>
/// Lists DirectShow video devices in the order OpenCV's DSHOW backend uses, and reads or writes the driver's
/// control ranges and values directly. OpenCV can't report ranges, and restoring through the driver is the only
/// way to put back the auto/manual flags exactly.
/// </summary>
internal static partial class DirectShowDevices
{
    private static readonly Guid SystemDeviceEnum = new("62BE5D10-60EB-11d0-BD3B-00A0C911CE86");
    private static readonly Guid VideoInputDeviceCategory = new("860BB310-5D01-11d0-BD3B-00A0C911CE86");
    private static readonly Guid PropertyBagIid = new("55272A00-42CB-11CE-8135-00AA004BB851");
    private static readonly Guid BaseFilterIid = new("56A86895-0AD4-11CE-B03A-0020AF0BA770");

    private const int FlagAuto = 1;
    private const int FlagManual = 2;

    private static readonly (string Name, int Id)[] ProcAmpProperties =
    [
        ("Brightness", 0), ("Contrast", 1), ("Hue", 2), ("Saturation", 3), ("Sharpness", 4), ("Gamma", 5),
        ("ColorEnable", 6), ("WhiteBalance", 7), ("BacklightCompensation", 8), ("Gain", 9),
    ];

    private static readonly (string Name, int Id)[] CameraControlProperties =
    [
        ("Pan", 0), ("Tilt", 1), ("Roll", 2), ("Zoom", 3), ("Exposure", 4), ("Iris", 5), ("Focus", 6),
    ];

    public static IReadOnlyList<DirectShowDevice> List()
    {
        var result = new List<DirectShowDevice>();
        foreach (var (index, moniker) in EnumerateMonikers())
        {
            try
            {
                var (name, path) = ReadNames(moniker);
                result.Add(new DirectShowDevice(index, name ?? $"(device {index})", path));
            }
            finally
            {
                Marshal.ReleaseComObject(moniker);
            }
        }

        return result;
    }

    /// <summary>Reads every control the driver exposes for the device at <paramref name="index"/>.</summary>
    public static IReadOnlyList<DirectShowControl> ReadControls(int index)
    {
        var controls = new List<DirectShowControl>();
        WithFilter(index, filter =>
        {
            if (filter is IAMVideoProcAmp amp)
            {
                foreach (var (name, id) in ProcAmpProperties)
                {
                    if (amp.GetRange(id, out var min, out var max, out var step, out var def, out var caps) == 0 &&
                        amp.Get(id, out var value, out var flags) == 0)
                    {
                        controls.Add(new DirectShowControl("IAMVideoProcAmp", name, id, min, max, step, def,
                            (caps & FlagAuto) != 0, (caps & FlagManual) != 0, value, (flags & FlagAuto) != 0));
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
                        controls.Add(new DirectShowControl("IAMCameraControl", name, id, min, max, step, def,
                            (caps & FlagAuto) != 0, (caps & FlagManual) != 0, value, (flags & FlagAuto) != 0));
                    }
                }
            }
        });
        return controls;
    }

    /// <summary>Writes the given values and auto/manual flags back to the driver. Returns the controls that failed.</summary>
    public static IReadOnlyList<string> Restore(int index, IEnumerable<DirectShowControl> snapshot)
    {
        var failed = new List<string>();
        WithFilter(index, filter =>
        {
            // Values first, then the auto flags, so an auto control isn't switched back to manual by a later write.
            foreach (var c in snapshot.OrderBy(c => c.IsAuto))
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
                    failed.Add($"{c.Name} (0x{hr:X8})");
                }
            }
        });
        return failed;
    }

    private static void WithFilter(int index, Action<object> action)
    {
        foreach (var (i, moniker) in EnumerateMonikers())
        {
            try
            {
                if (i != index)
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

        throw new ArgumentOutOfRangeException(nameof(index), $"There is no DirectShow video device {index}.");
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
