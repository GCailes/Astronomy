using SkyCam.Capture.OpenCv;
using SkyCam.Core;
using SkyCam.Core.Sources;

namespace SkyCam.App.Services;

/// <summary>Composition-root factory that knows every concrete frame source.</summary>
public sealed class FrameSourceFactory(TimeProvider time) : IFrameSourceFactory
{
    public IFrameSource Create(SourceRequest request) => request switch
    {
        WebcamSourceRequest w => new OpenCvWebcamSource(
            new WebcamOptions { DeviceIndex = w.DeviceIndex, Backend = w.Backend, Requested = w.Requested },
            time),
        ReplaySourceRequest r => new ReplaySource(r.Options, time),
        _ => throw new NotSupportedException($"Unknown source request {request.GetType().Name}."),
    };
}
