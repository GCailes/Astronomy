using SkyCam.Core.Recording;

namespace SkyCam.App.Services;

/// <summary>Creates the recorder behind the Record toggle (a seam so tests can supply a fake).</summary>
public interface IRecorderFactory
{
    IFrameRecorder Create(RecorderOptions options);
}

public sealed class ContinuousRecorderFactory(TimeProvider time) : IRecorderFactory
{
    public IFrameRecorder Create(RecorderOptions options) => new ContinuousRecorder(options, time);
}
