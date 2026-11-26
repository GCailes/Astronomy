using SkyCam.App.ViewModels;
using SkyCam.Core;

namespace SkyCam.App;

/// <summary>The source and capture method the command line asks for (null where it says nothing).</summary>
public sealed record StartupSource(SourceKind? Kind, CaptureMethod? Method, string? Error = null)
{
    /// <summary>
    /// Maps <c>--Source</c>, <c>--CaptureMethod</c> and <c>--Backend</c> to the picker. <c>--Source Camera</c> is the
    /// camera with its saved method; the older <c>--Source FlashCap</c> is the camera with Standard capture and
    /// <c>--Source Webcam</c> the camera with OpenCV (DirectShow, or Media Foundation with <c>--Backend Msmf</c> or
    /// <c>Any</c>, which tries Media Foundation first). <c>--Backend</c> on its own picks that OpenCV method;
    /// <c>--CaptureMethod</c> wins over both. An unknown source is reported in <see cref="Error"/>.
    /// </summary>
    public static StartupSource From(string? source, CaptureMethod? method, CaptureBackend? backend)
    {
        var openCv = backend is CaptureBackend.Msmf or CaptureBackend.Any
            ? CaptureMethod.OpenCvMediaFoundation
            : CaptureMethod.OpenCvDirectShow;
        var text = source?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            var implied = method ?? (backend is null ? null : openCv);
            return new StartupSource(implied is null ? null : SourceKind.Camera, implied);
        }

        return text.ToUpperInvariant() switch
        {
            "CAMERA" => new StartupSource(SourceKind.Camera, method ?? (backend is null ? null : openCv)),
            "FLASHCAP" => new StartupSource(SourceKind.Camera, method ?? CaptureMethod.Standard),
            "WEBCAM" => new StartupSource(SourceKind.Camera, method ?? openCv),
            "REPLAY" => new StartupSource(SourceKind.Replay, method),
            "SIMULATOR" => new StartupSource(SourceKind.Simulator, method),
            _ => new StartupSource(null, method, $"Unknown --Source '{text}'. Use Camera, Replay or Simulator."),
        };
    }
}
