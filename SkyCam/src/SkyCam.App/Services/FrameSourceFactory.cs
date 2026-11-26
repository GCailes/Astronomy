using SkyCam.Capture.FlashCap;
using SkyCam.Capture.OpenCv;
using SkyCam.Core;
using SkyCam.Core.Sources;
using SkyCam.Simulation.Link;

namespace SkyCam.App.Services;

/// <summary>Composition-root factory that knows every concrete frame source.</summary>
public sealed class FrameSourceFactory(TimeProvider time) : IFrameSourceFactory
{
    public IFrameSource Create(SourceRequest request) => request switch
    {
        WebcamSourceRequest w => new OpenCvWebcamSource(
            new WebcamOptions { DeviceIndex = w.DeviceIndex, Backend = w.Backend, Requested = w.Requested, DeviceName = w.DeviceName },
            time),
        FlashCapSourceRequest f => new FlashCapWebcamSource(
            new FlashCapOptions
            {
                DeviceName = f.DeviceName,
                DeviceIndex = f.DeviceIndex,
                DeviceId = f.DeviceId,
                Width = f.Width,
                Height = f.Height,
                FramesPerSecond = f.FramesPerSecond,
                FourCC = f.FourCC,
            },
            time),
        ReplaySourceRequest r => new ReplaySource(r.Options, time),
        SimulatorSourceRequest s => new SimulatorLinkSource(new SimulatorLinkSourceOptions { Channel = s.Channel }),
        _ => throw new NotSupportedException($"Unknown source request {request.GetType().Name}."),
    };
}
