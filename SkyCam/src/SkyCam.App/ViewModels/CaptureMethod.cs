using SkyCam.Core;

namespace SkyCam.App.ViewModels;

/// <summary>How a camera is read (the Camera source's Advanced setting).</summary>
public enum CaptureMethod
{
    /// <summary>FlashCap through DirectShow: saves the camera's own JPEGs, low CPU. The default.</summary>
    Standard,

    /// <summary>OpenCV with its DirectShow backend (decodes every frame; for comparison and testing).</summary>
    OpenCvDirectShow,

    /// <summary>OpenCV with its Media Foundation backend (slow to start at 4K; settings may not read back).</summary>
    OpenCvMediaFoundation,
}

/// <summary>An entry in the Capture method drop-down.</summary>
public sealed record CaptureMethodChoice(CaptureMethod Method, string Title, string ToolTip)
{
    public static IReadOnlyList<CaptureMethodChoice> All { get; } =
    [
        new(
            CaptureMethod.Standard,
            "Standard (recommended)",
            "Saves the camera's own JPEGs as they arrive: low CPU and the full frame rate. Use this unless you are testing."),
        new(
            CaptureMethod.OpenCvDirectShow,
            "OpenCV - DirectShow",
            "OpenCV through DirectShow, for comparison and testing. Decodes every frame (more CPU, often a lower frame rate); recordings are re-compressed."),
        new(
            CaptureMethod.OpenCvMediaFoundation,
            "OpenCV - Media Foundation",
            "OpenCV through Media Foundation, for testing. Slow to start at 4K (up to a minute or more), and exposure and gain may not read back."),
    ];

    public static CaptureMethodChoice For(CaptureMethod method) => All.First(c => c.Method == method);

    /// <summary>The OpenCV backend (and camera numbering) the method uses; Standard opens by DirectShow index.</summary>
    public static CaptureBackend BackendOf(CaptureMethod method) =>
        method == CaptureMethod.OpenCvMediaFoundation ? CaptureBackend.Msmf : CaptureBackend.DShow;

    public override string ToString() => Title;
}
