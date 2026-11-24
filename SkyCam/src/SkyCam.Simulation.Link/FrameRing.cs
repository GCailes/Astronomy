using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using OpenCvSharp;
using SkyCam.Core;

namespace SkyCam.Simulation.Link;

/// <summary>
/// A ring of frame slots in a named memory-mapped file. The server writes each frame into the next slot; the client
/// copies it out when told (over the pipe) that it is ready.
/// </summary>
/// <remarks>
/// Each slot starts with a small header. Its sequence number works as a seqlock: the writer sets it to −1 while
/// writing and to the frame's sequence when done, so a reader that finds a different sequence before or after
/// copying knows the slot was overwritten (the reader fell more than a ring behind) and drops that frame.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe class FrameRing : IDisposable
{
    public const int SlotHeaderSize = 64;

    private const int OffsetSequence = 0;
    private const int OffsetWidth = 8;
    private const int OffsetHeight = 12;
    private const int OffsetType = 16;
    private const int OffsetLength = 24;

    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;
    private readonly byte* _base;

    private FrameRing(MemoryMappedFile file, string mapName, int slotCount, long slotSize)
    {
        _file = file;
        MapName = mapName;
        SlotCount = slotCount;
        SlotSize = slotSize;
        _view = file.CreateViewAccessor(0, slotCount * slotSize);
        byte* pointer = null;
        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
        _base = pointer + _view.PointerOffset;
    }

    public string MapName { get; }

    public int SlotCount { get; }

    /// <summary>Bytes per slot, header included.</summary>
    public long SlotSize { get; }

    public long MaxImageBytes => SlotSize - SlotHeaderSize;

    /// <summary>Creates the ring (server side). The map name is unique to this instance.</summary>
    public static FrameRing Create(string channel, int slotCount, long maxImageBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(slotCount, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxImageBytes, 1);
        var slotSize = SlotHeaderSize + ((maxImageBytes + 4095) / 4096 * 4096);
        var name = $"SkyCam.Simulator.{channel}.frames.{Guid.NewGuid():N}";
        var file = MemoryMappedFile.CreateNew(name, slotCount * slotSize, MemoryMappedFileAccess.ReadWrite);
        var ring = new FrameRing(file, name, slotCount, slotSize);
        for (var i = 0; i < slotCount; i++)
        {
            *(long*)ring.Slot(i) = -1;
        }

        return ring;
    }

    /// <summary>Opens an existing ring (client side).</summary>
    public static FrameRing Open(string mapName, int slotCount, long slotSize)
    {
        var file = MemoryMappedFile.OpenExisting(mapName, MemoryMappedFileRights.ReadWrite);
        return new FrameRing(file, mapName, slotCount, slotSize);
    }

    /// <summary>Copies a frame's pixels into the slot for its sequence number and returns the slot index.</summary>
    public int Write(Frame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var image = frame.Image;
        var length = (long)image.Total() * image.ElemSize();
        if (length > MaxImageBytes)
        {
            throw new InvalidOperationException($"A {image.Width}x{image.Height} frame ({length} bytes) does not fit a {MaxImageBytes}-byte slot.");
        }

        var slot = (int)(frame.Sequence % SlotCount);
        var p = Slot(slot);
        Volatile.Write(ref *(long*)(p + OffsetSequence), -1);
        *(int*)(p + OffsetWidth) = image.Width;
        *(int*)(p + OffsetHeight) = image.Height;
        *(int*)(p + OffsetType) = image.Type().Value;
        *(long*)(p + OffsetLength) = length;

        using var continuous = image.IsContinuous() ? null : image.Clone();
        var source = (continuous ?? image).DataPointer;
        Buffer.MemoryCopy(source, p + SlotHeaderSize, MaxImageBytes, length);
        Volatile.Write(ref *(long*)(p + OffsetSequence), frame.Sequence);
        return slot;
    }

    /// <summary>
    /// Copies the image out of a slot if it still holds <paramref name="sequence"/>. Returns null when the slot has
    /// already been overwritten (or is being written).
    /// </summary>
    public Mat? TryRead(int slot, long sequence)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slot, SlotCount);
        var p = Slot(slot);
        if (Volatile.Read(ref *(long*)(p + OffsetSequence)) != sequence)
        {
            return null;
        }

        var width = *(int*)(p + OffsetWidth);
        var height = *(int*)(p + OffsetHeight);
        var type = new MatType(*(int*)(p + OffsetType));
        var length = *(long*)(p + OffsetLength);
        var image = new Mat(height, width, type);
        try
        {
            if ((long)image.Total() * image.ElemSize() != length)
            {
                throw new InvalidDataException("Frame slot header is inconsistent.");
            }

            Buffer.MemoryCopy(p + SlotHeaderSize, (void*)image.DataPointer, length, length);
            if (Volatile.Read(ref *(long*)(p + OffsetSequence)) != sequence)
            {
                image.Dispose();
                return null; // torn: overwritten while copying
            }

            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose();
        _file.Dispose();
    }

    private byte* Slot(int index) => _base + (index * SlotSize);
}
