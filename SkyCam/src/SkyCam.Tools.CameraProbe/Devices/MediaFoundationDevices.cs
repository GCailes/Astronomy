using System.Runtime.InteropServices;

namespace SkyCam.Tools.CameraProbe.Devices;

/// <summary>A video capture device as Media Foundation lists it. <see cref="Index"/> is OpenCV's MSMF index.</summary>
public sealed record MediaFoundationDevice(int Index, string Name, string? SymbolicLink);

/// <summary>
/// Lists Media Foundation video capture sources in the order OpenCV's MSMF backend uses (MFEnumDeviceSources).
/// IMFAttributes / IMFActivate are called through their vtables to avoid declaring the 30-method interfaces.
/// </summary>
internal static unsafe class MediaFoundationDevices
{
    private const uint MfVersion = 0x00020070;

    private static readonly Guid SourceType = new("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3");
    private static readonly Guid SourceTypeVidcap = new("8ac3587a-4ae7-42d8-99e0-0a6013eef90f");
    private static readonly Guid FriendlyName = new("60d0e559-52f8-4fa2-bbce-acdb34a8ec01");
    private static readonly Guid SymbolicLink = new("58f0aad8-22bf-4f8a-bb3d-d2c4978c6e2f");

    // Vtable slots (IUnknown takes 0-2).
    private const int SlotRelease = 2;
    private const int SlotGetAllocatedString = 13;
    private const int SlotSetGuid = 24;

    public static IReadOnlyList<MediaFoundationDevice> List()
    {
        Check(MFStartup(MfVersion, 0), "MFStartup");
        IntPtr attributes = IntPtr.Zero;
        IntPtr devices = IntPtr.Zero;
        uint count = 0;
        try
        {
            Check(MFCreateAttributes(out attributes, 1), "MFCreateAttributes");
            var key = SourceType;
            var value = SourceTypeVidcap;
            var setGuid = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Slot(attributes, SlotSetGuid);
            Check(setGuid(attributes, &key, &value), "IMFAttributes.SetGUID");
            Check(MFEnumDeviceSources(attributes, out devices, out count), "MFEnumDeviceSources");

            var result = new List<MediaFoundationDevice>((int)count);
            for (var i = 0; i < count; i++)
            {
                var activate = Marshal.ReadIntPtr(devices, i * IntPtr.Size);
                try
                {
                    var name = GetString(activate, FriendlyName) ?? $"(device {i})";
                    result.Add(new MediaFoundationDevice(i, name, GetString(activate, SymbolicLink)));
                }
                finally
                {
                    Release(activate);
                }
            }

            return result;
        }
        finally
        {
            if (devices != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(devices);
            }

            if (attributes != IntPtr.Zero)
            {
                Release(attributes);
            }

            _ = MFShutdown();
        }
    }

    private static string? GetString(IntPtr obj, Guid key)
    {
        var getString = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, uint*, int>)Slot(obj, SlotGetAllocatedString);
        IntPtr text;
        uint length;
        if (getString(obj, &key, &text, &length) != 0)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(text, (int)length);
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    private static IntPtr Slot(IntPtr obj, int slot) => Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size);

    private static void Release(IntPtr obj) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(obj, SlotRelease))(obj);

    private static void Check(int hr, string what)
    {
        if (hr < 0)
        {
            throw new COMException($"{what} failed (0x{hr:X8}).", hr);
        }
    }

    [DllImport("mfplat.dll")]
    private static extern int MFStartup(uint version, uint flags);

    [DllImport("mfplat.dll")]
    private static extern int MFShutdown();

    [DllImport("mfplat.dll")]
    private static extern int MFCreateAttributes(out IntPtr attributes, uint initialSize);

    [DllImport("mf.dll")]
    private static extern int MFEnumDeviceSources(IntPtr attributes, out IntPtr sourceActivate, out uint count);
}
