using OpenCvSharp;
using SkyCam.Core.Pipeline;

namespace SkyCam.Core.Tests;

public sealed class DropCountingChannelTests
{
    [Theory]
    [InlineData(FullChannelPolicy.DropOldest, new long[] { 3, 4 })]
    [InlineData(FullChannelPolicy.DropNewest, new long[] { 0, 4 })]
    [InlineData(FullChannelPolicy.DropIncoming, new long[] { 0, 1 })]
    public void Counts_and_disposes_dropped_frames(FullChannelPolicy policy, long[] expectedRemaining)
    {
        var channel = FrameChannel.Create(capacity: 2, policy);
        var frames = Enumerable.Range(0, 5).Select(i => NewFrame(i)).ToList();

        foreach (var frame in frames)
        {
            Assert.True(channel.TryWrite(frame));
        }

        Assert.Equal(3, channel.DroppedCount);

        var remaining = new List<long>();
        while (channel.Reader.TryRead(out var frame))
        {
            Assert.False(frame.IsDisposed);
            remaining.Add(frame.Sequence);
            frame.Dispose();
        }

        Assert.Equal(expectedRemaining, remaining);
        Assert.Equal(3, frames.Count(f => f.IsDisposed && !expectedRemaining.Contains(f.Sequence)));
    }

    [Fact]
    public void Wait_policy_never_drops()
    {
        var channel = FrameChannel.Create(capacity: 2, FullChannelPolicy.Wait);
        using var a = NewFrame(0);
        using var b = NewFrame(1);
        using var c = NewFrame(2);

        Assert.True(channel.TryWrite(a));
        Assert.True(channel.TryWrite(b));
        Assert.False(channel.TryWrite(c));
        Assert.Equal(0, channel.DroppedCount);
        Assert.False(c.IsDisposed);
    }

    [Fact]
    public async Task Counting_is_thread_safe_under_a_fast_producer()
    {
        var channel = new DropCountingChannel<int>(capacity: 4, FullChannelPolicy.DropOldest);
        const int total = 10_000;

        var producer = Task.Run(() =>
        {
            for (var i = 0; i < total; i++)
            {
                channel.TryWrite(i);
            }

            channel.TryComplete();
        });

        long read = 0;
        await foreach (var _ in channel.Reader.ReadAllAsync())
        {
            read++;
        }

        await producer;
        Assert.Equal(total, read + channel.DroppedCount);
    }

    [Fact]
    public void Drain_disposes_queued_frames()
    {
        var channel = FrameChannel.Create(capacity: 4);
        var frames = Enumerable.Range(0, 3).Select(i => NewFrame(i)).ToList();
        frames.ForEach(f => channel.TryWrite(f));

        Assert.Equal(3, FrameChannel.DrainAndDispose(channel.Reader));
        Assert.All(frames, f => Assert.True(f.IsDisposed));
    }

    [Fact]
    public void Frame_clone_is_independent()
    {
        using var original = NewFrame(7);
        using var copy = original.Clone();
        original.Dispose();

        Assert.True(original.IsDisposed);
        Assert.False(copy.IsDisposed);
        Assert.Equal(7, copy.Sequence);
        Assert.Equal(1, copy.Image.At<byte>(0, 0));
        Assert.Throws<ObjectDisposedException>(original.Clone);
    }

    private static Frame NewFrame(long sequence) =>
        new(new Mat(2, 2, MatType.CV_8UC1, new Scalar(1)), DateTimeOffset.UnixEpoch, sequence, CameraSettings.Unknown);
}
