using System.Threading.Channels;

namespace SkyCam.Core.Pipeline;

/// <summary>What a bounded channel does when a write arrives and it is full.</summary>
public enum FullChannelPolicy
{
    /// <summary>Discard the oldest queued item to make room (keeps the stream as fresh as possible).</summary>
    DropOldest,

    /// <summary>Discard the newest queued item to make room.</summary>
    DropNewest,

    /// <summary>Discard the item being written.</summary>
    DropIncoming,

    /// <summary>Writers wait for space. Nothing is dropped; use only where back-pressure is acceptable.</summary>
    Wait,
}

/// <summary>
/// A bounded channel that counts the items it drops and optionally disposes them (plan §4.4).
/// Use it between pipeline stages so a slow consumer never stalls the producer.
/// </summary>
public sealed class DropCountingChannel<T>
{
    private readonly Channel<T> _channel;
    private readonly Action<T>? _onDropped;
    private long _dropped;

    public DropCountingChannel(
        int capacity,
        FullChannelPolicy policy = FullChannelPolicy.DropOldest,
        Action<T>? onDropped = null,
        bool singleReader = true,
        bool singleWriter = true)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
        Policy = policy;
        _onDropped = onDropped;

        var options = new BoundedChannelOptions(capacity)
        {
            FullMode = policy switch
            {
                FullChannelPolicy.DropOldest => BoundedChannelFullMode.DropOldest,
                FullChannelPolicy.DropNewest => BoundedChannelFullMode.DropNewest,
                FullChannelPolicy.DropIncoming => BoundedChannelFullMode.DropWrite,
                FullChannelPolicy.Wait => BoundedChannelFullMode.Wait,
                _ => throw new ArgumentOutOfRangeException(nameof(policy)),
            },
            SingleReader = singleReader,
            SingleWriter = singleWriter,
            AllowSynchronousContinuations = false,
        };

        _channel = Channel.CreateBounded<T>(options, ItemDropped);
    }

    public int Capacity { get; }

    public FullChannelPolicy Policy { get; }

    public ChannelReader<T> Reader => _channel.Reader;

    public ChannelWriter<T> Writer => _channel.Writer;

    /// <summary>Number of items dropped because the channel was full.</summary>
    public long DroppedCount => Interlocked.Read(ref _dropped);

    /// <summary>
    /// Writes without waiting. With a drop policy this succeeds unless the channel is completed (an item may be
    /// dropped instead). With <see cref="FullChannelPolicy.Wait"/> it also fails when full. On <c>false</c> the
    /// caller still owns <paramref name="item"/>.
    /// </summary>
    public bool TryWrite(T item) => _channel.Writer.TryWrite(item);

    /// <summary>Writes, waiting for space only under <see cref="FullChannelPolicy.Wait"/>.</summary>
    public ValueTask WriteAsync(T item, CancellationToken ct = default) => _channel.Writer.WriteAsync(item, ct);

    public bool TryComplete(Exception? error = null) => _channel.Writer.TryComplete(error);

    private void ItemDropped(T item)
    {
        Interlocked.Increment(ref _dropped);
        _onDropped?.Invoke(item);
    }
}

/// <summary>Helpers for channels of <see cref="Frame"/>.</summary>
public static class FrameChannel
{
    /// <summary>Creates a bounded frame channel that disposes the frames it drops.</summary>
    public static DropCountingChannel<Frame> Create(
        int capacity,
        FullChannelPolicy policy = FullChannelPolicy.DropOldest,
        bool singleReader = true,
        bool singleWriter = true) =>
        new(capacity, policy, static f => f.Dispose(), singleReader, singleWriter);

    /// <summary>Takes and disposes every frame still queued. Used when a source shuts down.</summary>
    public static int DrainAndDispose(ChannelReader<Frame> reader)
    {
        var count = 0;
        while (reader.TryRead(out var frame))
        {
            frame.Dispose();
            count++;
        }

        return count;
    }
}
