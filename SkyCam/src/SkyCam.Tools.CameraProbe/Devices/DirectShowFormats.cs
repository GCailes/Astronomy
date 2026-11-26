using System.Runtime.InteropServices;

namespace SkyCam.Tools.CameraProbe.Devices;

/// <summary>A format the device's capture pin advertises (IAMStreamConfig).</summary>
public sealed record DirectShowFormat(int Width, int Height, string FourCC, double MaxFps, double MinFps);

internal static unsafe partial class DirectShowDevices
{
    private static readonly Guid StreamConfigIid = new("C6E13340-30AC-11d0-A18C-00A0C9118956");
    private static readonly Guid FormatVideoInfo = new("05589f80-c356-11ce-bf01-00aa0055595a");
    private static readonly Guid FormatVideoInfo2 = new("f72a76A0-eb0a-11d0-ace4-0000c0cc16ba");

    // Vtable slots.
    private const int SlotEnumPins = 10;      // IBaseFilter
    private const int SlotEnumNext = 3;       // IEnumPins
    private const int SlotQueryDirection = 9; // IPin
    private const int SlotGetNumberOfCapabilities = 5; // IAMStreamConfig
    private const int SlotGetStreamCaps = 6;

    /// <summary>Lists the formats advertised by the device's output pin(s), de-duplicated.</summary>
    public static IReadOnlyList<DirectShowFormat> ReadFormats(int index)
    {
        var formats = new List<DirectShowFormat>();
        WithFilter(index, filterObject =>
        {
            // EnumPins has to be called through an IBaseFilter pointer, not the object's IUnknown.
            var unknown = Marshal.GetIUnknownForObject(filterObject);
            var iid = BaseFilterIid;
            var hr = Marshal.QueryInterface(unknown, in iid, out var filter);
            Marshal.Release(unknown);
            Check(hr, "QueryInterface(IBaseFilter)");
            try
            {
                IntPtr enumPins;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)VSlot(filter, SlotEnumPins))(filter, &enumPins), "EnumPins");
                try
                {
                    while (true)
                    {
                        IntPtr pin;
                        uint fetched;
                        if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, uint*, int>)VSlot(enumPins, SlotEnumNext))(enumPins, 1, &pin, &fetched) != 0 || fetched == 0)
                        {
                            break;
                        }

                        try
                        {
                            int direction;
                            ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)VSlot(pin, SlotQueryDirection))(pin, &direction);
                            if (direction == 1)
                            {
                                ReadPinFormats(pin, formats);
                            }
                        }
                        finally
                        {
                            Marshal.Release(pin);
                        }
                    }
                }
                finally
                {
                    Marshal.Release(enumPins);
                }
            }
            finally
            {
                Marshal.Release(filter);
            }
        });

        return formats.Distinct().ToList();
    }

    private static void ReadPinFormats(IntPtr pin, List<DirectShowFormat> formats)
    {
        var iid = StreamConfigIid;
        if (Marshal.QueryInterface(pin, in iid, out var config) != 0)
        {
            return;
        }

        try
        {
            int count, size;
            if (((delegate* unmanaged[Stdcall]<IntPtr, int*, int*, int>)VSlot(config, SlotGetNumberOfCapabilities))(config, &count, &size) != 0)
            {
                return;
            }

            var caps = stackalloc byte[Math.Max(size, 128)];
            for (var i = 0; i < count; i++)
            {
                IntPtr mt;
                if (((delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr*, byte*, int>)VSlot(config, SlotGetStreamCaps))(config, i, &mt, caps) != 0)
                {
                    continue;
                }

                try
                {
                    var media = (AmMediaType*)mt;
                    var header = media->FormatType == FormatVideoInfo ? 48 : media->FormatType == FormatVideoInfo2 ? 72 : -1;
                    if (header < 0 || media->Format == IntPtr.Zero)
                    {
                        continue;
                    }

                    var bmi = (byte*)media->Format + header;
                    var width = *(int*)(bmi + 4);
                    var height = Math.Abs(*(int*)(bmi + 8));
                    var minInterval = *(long*)(caps + 104);
                    var maxInterval = *(long*)(caps + 112);
                    formats.Add(new DirectShowFormat(width, height, SubtypeToFourCC(media->SubType),
                        minInterval > 0 ? Math.Round(1e7 / minInterval, 3) : 0,
                        maxInterval > 0 ? Math.Round(1e7 / maxInterval, 3) : 0));
                }
                finally
                {
                    FreeMediaType(mt);
                }
            }
        }
        finally
        {
            Marshal.Release(config);
        }
    }

    internal static string SubtypeToFourCC(Guid subtype)
    {
        var bytes = subtype.ToByteArray();
        Span<char> chars = stackalloc char[4];
        for (var i = 0; i < 4; i++)
        {
            chars[i] = bytes[i] is >= 32 and < 127 ? (char)bytes[i] : '?';
        }

        // RGB24 and friends use registered GUIDs rather than FOURCC-based ones.
        return subtype.ToString().EndsWith("-0000-0010-8000-00aa00389b71", StringComparison.OrdinalIgnoreCase)
            ? new string(chars)
            : subtype.ToString();
    }

    private static void FreeMediaType(IntPtr mt)
    {
        var media = (AmMediaType*)mt;
        if (media->Format != IntPtr.Zero)
        {
            Marshal.FreeCoTaskMem(media->Format);
        }

        if (media->Unknown != IntPtr.Zero)
        {
            Marshal.Release(media->Unknown);
        }

        Marshal.FreeCoTaskMem(mt);
    }

    private static IntPtr VSlot(IntPtr obj, int slot) => Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size);

    private static void Check(int hr, string what)
    {
        if (hr < 0)
        {
            throw new COMException($"{what} failed (0x{hr:X8}).", hr);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AmMediaType
    {
        public Guid MajorType;
        public Guid SubType;
        public int FixedSizeSamples;
        public int TemporalCompression;
        public uint SampleSize;
        public Guid FormatType;
        public IntPtr Unknown;
        public uint FormatSize;
        public IntPtr Format;
    }
}
