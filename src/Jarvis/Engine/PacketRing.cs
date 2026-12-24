using System.Runtime.InteropServices;

namespace Jarvis.Engine;

/// <summary>One encoded frame. The bytes live in unmanaged memory owned by <see cref="Segment"/>.</summary>
public readonly unsafe record struct Packet(nint Data, int Length, long Time, long Duration, bool IsKey)
{
    public ReadOnlySpan<byte> Bytes => new((void*)Data, Length);
}

/// <summary>
/// A keyframe and the frames that depend on it. Reference counted, so a clip can still be writing
/// a segment to disk after the ring has moved past it.
/// Its memory comes straight from Windows and goes straight back. The usual allocator holds on to
/// some of what is freed, and its fixed blocks were never quite full.
/// </summary>
public sealed unsafe class Segment
{
    /// <summary>Addresses are plentiful, so each segment gets far more than it needs. Memory is added in steps, as frames arrive.</summary>
    private const int Room = 64 << 20, Step = 32 << 10;

    private readonly List<nint> _blocks = [];
    private int _used, _size, _room, _refs = 1;

    internal readonly List<Packet> Packets = [];
    public long Start => Packets[0].Time;
    public long Bytes { get; private set; }

    internal void Add(ReadOnlySpan<byte> data, long time, long duration, bool key)
    {
        const uint commit = 0x1000, reserve = 0x2000, noAccess = 1, readWrite = 4;
        if (_blocks.Count == 0 || _used + data.Length > _room)
        {
            _room = Math.Max(Room, data.Length + Step);
            nint block = VirtualAlloc(0, _room, reserve, noAccess);
            if (block == 0) throw new OutOfMemoryException();
            _blocks.Add(block);
            _used = _size = 0;
        }
        if (_used + data.Length > _size)
        {
            int more = (_used + data.Length - _size + Step - 1) / Step * Step;
            if (VirtualAlloc(_blocks[^1] + _size, more, commit, readWrite) == 0) throw new OutOfMemoryException();
            _size += more;
            Bytes += more;
        }
        nint p = _blocks[^1] + _used;
        data.CopyTo(new Span<byte>((void*)p, data.Length));
        _used += data.Length;
        Packets.Add(new Packet(p, data.Length, time, duration, key));
    }

    internal void AddRef() => Interlocked.Increment(ref _refs);

    internal void Release()
    {
        if (Interlocked.Decrement(ref _refs) != 0) return;
        const uint release = 0x8000;
        foreach (nint b in _blocks) VirtualFree(b, 0, release);
        _blocks.Clear();
    }

    [DllImport("kernel32")] private static extern nint VirtualAlloc(nint address, nint size, uint type, uint protect);
    [DllImport("kernel32")] private static extern bool VirtualFree(nint address, nint size, uint type);
}

/// <summary>A run of packets that starts on a keyframe. Dispose to let go of the memory.</summary>
public sealed class PacketSlice(List<Packet> packets, List<Segment> held) : IDisposable
{
    public IReadOnlyList<Packet> Packets => packets;
    public void Dispose()
    {
        foreach (var s in held) s.Release();
        held.Clear();
        packets.Clear();
    }
}

/// <summary>The last N seconds of encoded video, kept in memory.</summary>
public sealed class PacketRing(long length) : IDisposable
{
    /// <summary>A jump this long means the PC slept or stalled. Footage either side cannot share a clip.</summary>
    private const long MaxGap = 2 * Clock.Second;

    private readonly Lock _lock = new();
    private readonly Queue<Segment> _segments = new();
    private Segment? _current;
    private long _lastTime = long.MinValue;

    public void Add(ReadOnlySpan<byte> data, long time, long duration, bool key)
    {
        lock (_lock)
        {
            if (_lastTime != long.MinValue && time - _lastTime > MaxGap) Clear();
            _lastTime = time;
            if (key)
            {
                _current = new Segment();
                _segments.Enqueue(_current);
            }
            if (_current is null) return; // nothing decodable until the first keyframe
            _current.Add(data, time, duration, key);

            // Drop the oldest segment once the next one alone covers the full length.
            while (_segments.Count > 1 && _segments.ElementAt(1).Start <= time - length)
                _segments.Dequeue().Release();
        }
    }

    /// <summary>Packets from the keyframe at or before <paramref name="from"/>, up to <paramref name="to"/>.</summary>
    public PacketSlice Take(long from, long to)
    {
        lock (_lock)
        {
            var all = _segments.ToArray();
            int first = 0;
            for (int i = 0; i < all.Length; i++) if (all[i].Start <= from) first = i;
            return Collect(all.Skip(first), long.MinValue, to);
        }
    }

    /// <summary>Packets newer than <paramref name="after"/>. Used by a running recording.</summary>
    public PacketSlice TakeAfter(long after)
    {
        lock (_lock) return Collect(_segments, after, long.MaxValue);
    }

    private static PacketSlice Collect(IEnumerable<Segment> segments, long after, long to)
    {
        var packets = new List<Packet>();
        var held = new List<Segment>();
        foreach (var s in segments)
        {
            if (s.Packets[^1].Time <= after) continue;
            int before = packets.Count;
            foreach (var p in s.Packets) if (p.Time > after && p.Time <= to) packets.Add(p);
            if (packets.Count == before) continue;
            s.AddRef();
            held.Add(s);
        }
        return new PacketSlice(packets, held);
    }

    /// <summary>How much footage is held, and how much memory it takes.</summary>
    public (long Length, long Bytes) Stats
    {
        get
        {
            lock (_lock)
                return _segments.TryPeek(out var oldest)
                    ? (Math.Min(length, _lastTime - oldest.Start), _segments.Sum(s => s.Bytes))
                    : (0, 0);
        }
    }

    private void Clear()
    {
        while (_segments.TryDequeue(out var s)) s.Release();
        _current = null;
    }

    public void Dispose() { lock (_lock) Clear(); }
}
