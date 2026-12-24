using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;

namespace Jarvis.Engine;

public delegate void PacketHandler(ReadOnlySpan<byte> data, long time, long duration, bool isKey);

/// <summary>
/// H.264 or HEVC through Media Foundation. Uses the encoder chip of the GPU that drives the monitor
/// (NVENC, Quick Sync or AMF, whichever its driver registers) and falls back to Microsoft's CPU encoder.
/// Single threaded: call everything from the capture thread.
/// </summary>
public sealed unsafe class VideoEncoder : IDisposable
{
    private const int NoEvents = unchecked((int)0xC00D3E80), NeedMoreInput = unchecked((int)0xC00D6D72), StreamChange = unchecked((int)0xC00D6D61);
    private const int PoolSize = 16, MaxWaiting = 8;
    private static readonly Guid AdapterLuidKey = new("1d39518c-e220-4da8-a07f-ba172552d6b1");

    private readonly ID3D11Device _device;
    private readonly IMFTransform _transform;
    private readonly IMFMediaEventGenerator? _events; // null for the CPU encoder
    private readonly IMFDXGIDeviceManager? _manager;
    private readonly ID3D11Texture2D? _staging;
    private readonly List<Nv12Texture> _pool = [];
    private readonly Queue<(Nv12Texture Texture, IMFSample Sample)> _waiting = new();
    private readonly Queue<Nv12Texture> _encoding = new();
    private readonly PacketHandler _output;
    private readonly int _width, _height;
    private readonly long _duration;
    private readonly long _epoch = Clock.Now;
    private int _inputsWanted;
    private bool _drained;
    private Nv12Texture? _last; // the capture loop may submit this one again
    private int _rents, _spare = PoolSize;

    public string Name { get; }
    public bool IsHevc { get; }
    public bool IsHardware => _events is not null;
    public long Submitted { get; private set; }
    /// <summary>Frames are queueing, so every moment not spent serving the encoder makes it worse.</summary>
    public bool IsBehind => _waiting.Count > 0;

    /// <summary>Stream description for the MP4 writer, including the H.264 parameter sets. Null until the first frame is out.</summary>
    public IMFMediaType? OutputType { get; private set; }

    public static VideoEncoder Create(ID3D11Device device, int width, int height, int fps, int bitrate, PacketHandler output, bool forceSoftware = false, bool hevc = false, int keyframeSeconds = 1)
    {
        if (!forceSoftware)
        {
            using var dxgi = device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgi.GetAdapter();
            using var adapter1 = adapter.QueryInterface<IDXGIAdapter1>();
            foreach (var (activate, name) in Find(EnumFlag.EnumFlagHardware, Display.LuidOf(adapter1), hevc))
                using (activate)
                    try { return new VideoEncoder(device, activate, name, true, hevc, width, height, fps, bitrate, output, keyframeSeconds); }
                    catch (Exception e) { Log.Write($"Encoder '{name}' refused {width}x{height}@{fps}: {e.Message}"); }
        }
        if (hevc)
        {
            Log.Write("This GPU cannot encode HEVC, using H.264.");
            return Create(device, width, height, fps, bitrate, output, forceSoftware, false, keyframeSeconds);
        }
        foreach (var (activate, name) in Find(EnumFlag.EnumFlagSyncmft, null, false))
            using (activate)
                try { return new VideoEncoder(device, activate, name, false, false, width, height, fps, bitrate, output, keyframeSeconds); }
                catch (Exception e) { Log.Write($"Encoder '{name}' refused {width}x{height}@{fps}: {e.Message}"); }
        throw new InvalidOperationException("No H.264 encoder found. Update your graphics driver. On Windows N editions, install the Media Feature Pack.");
    }

    private static List<(IMFActivate, string)> Find(EnumFlag kind, long? luid, bool hevc)
    {
        using var filter = MediaFactory.MFCreateAttributes(1);
        if (luid is { } id) filter.SetBlob(AdapterLuidKey, BitConverter.GetBytes(id));
        var input = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = VideoFormatGuids.NV12 };
        var wanted = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = hevc ? VideoFormatGuids.Hevc : VideoFormatGuids.H264 };
        MediaFactory.MFTEnum2(TransformCategoryGuids.VideoEncoder, (uint)(kind | EnumFlag.EnumFlagSortandfilter), input, wanted, filter, out nint array, out uint count);
        var found = new List<(IMFActivate, string)>();
        for (int i = 0; i < count; i++)
        {
            var a = new IMFActivate(((nint*)array)[i]);
            string name;
            try { name = a.GetString(TransformAttributeKeys.MftFriendlyNameAttribute); } catch { name = "H.264 encoder"; }
            found.Add((a, name));
        }
        if (array != 0) Marshal.FreeCoTaskMem(array);
        return found;
    }

    private VideoEncoder(ID3D11Device device, IMFActivate activate, string name, bool hardware, bool hevc, int width, int height, int fps, int bitrate, PacketHandler output, int keyframeSeconds)
    {
        (_device, _output, _width, _height, Name, IsHevc) = (device, output, width, height, name, hevc);
        _duration = Clock.Second / fps;
        _transform = activate.ActivateObject<IMFTransform>();
        try
        {
            if (hardware)
            {
                _transform.Attributes.Set(TransformAttributeKeys.TransformAsyncUnlock, 1u);
                _manager = MediaFactory.MFCreateDXGIDeviceManager();
                _manager.ResetDevice(device).CheckError();
                _transform.ProcessMessage(TMessageType.MessageSetD3DManager, (nuint)_manager.NativePointer);
            }

            // Encoders disagree on whether these are read before or after the formats are set, so do both.
            Configure(fps, bitrate, fps * keyframeSeconds);
            using (var type = MakeType(hevc ? VideoFormatGuids.Hevc : VideoFormatGuids.H264, fps))
            {
                type.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)bitrate);
                type.Set(MediaTypeAttributeKeys.Mpeg2Profile, hevc ? 1u : 100u); // HEVC Main, H.264 High
                _transform.SetOutputType(0, type, 0);
            }
            using (var type = MakeType(VideoFormatGuids.NV12, fps)) _transform.SetInputType(0, type, 0);
            Configure(fps, bitrate, fps * keyframeSeconds);

            if (hardware) _events = _transform.QueryInterface<IMFMediaEventGenerator>();
            else _staging = device.CreateTexture2D(new Texture2DDescription(Format.NV12, (uint)width, (uint)height, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));

            _transform.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, 0);
            _transform.ProcessMessage(TMessageType.MessageNotifyStartOfStream, 0);
        }
        catch { Dispose(); throw; }
    }

    private IMFMediaType MakeType(Guid subtype, int fps)
    {
        var t = MediaFactory.MFCreateMediaType();
        t.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        t.Set(MediaTypeAttributeKeys.Subtype, subtype);
        t.Set(MediaTypeAttributeKeys.FrameSize, Pack(_width, _height));
        t.Set(MediaTypeAttributeKeys.FrameRate, Pack(fps, 1));
        t.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1));
        t.Set(MediaTypeAttributeKeys.InterlaceMode, 2u);      // progressive
        t.Set(MediaTypeAttributeKeys.VideoPrimaries, 2u);     // BT.709
        t.Set(MediaTypeAttributeKeys.TransferFunction, 5u);   // BT.709
        t.Set(MediaTypeAttributeKeys.YuvMatrix, 1u);          // BT.709
        t.Set(MediaTypeAttributeKeys.VideoNominalRange, 2u);  // 16-235
        return t;
    }

    internal static ulong Pack(int high, int low) => (ulong)(uint)high << 32 | (uint)low;

    private void Configure(int fps, int bitrate, int keyframeEvery)
    {
        var iid = new Guid("901db4c7-31ce-41a2-85dc-8fa0bf41b8da"); // ICodecAPI
        if (Marshal.QueryInterface(_transform.NativePointer, in iid, out nint api) < 0) return;
        const ushort ui4 = 19, boolean = 11;
        Set("1c0608e9-370c-4710-8a58-cb6181c42423", ui4, 1);                    // rate control: VBR with a ceiling
        Set("f7222374-2144-4815-b550-a37f8e12ee52", ui4, (uint)bitrate);        // average
        Set("9651eae4-39b9-4ebf-85ef-d7f444ec7465", ui4, (uint)(bitrate * 1.5)); // ceiling
        Set("95f31b26-95a4-41aa-9303-246a7fc6eef1", ui4, (uint)keyframeEvery);  // every second while capturing, so clips start close to where asked
        Set("8d390aac-dc5c-4200-b57f-814d04babab2", ui4, 0);                    // no B-frames: packets come out in display order
        Set("9c27891a-ed7a-40e1-88e8-b22727a024ee", boolean, 0xFFFF);           // low latency
        Marshal.Release(api);

        void Set(string key, ushort kind, uint value)
        {
            var guid = new Guid(key);
            var variant = stackalloc ulong[3];
            variant[0] = kind; variant[1] = value; variant[2] = 0;
            ((delegate* unmanaged[Stdcall]<nint, Guid*, void*, int>)(*(nint**)api)[9])(api, &guid, variant); // optional: encoders reject what they lack
        }
    }

    internal int PoolCount => _pool.Count;

    /// <summary>A texture the encoder is not reading, or null if it has fallen behind.</summary>
    public Nv12Texture? Rent()
    {
        if (_waiting.Count >= MaxWaiting) return null;
        Nv12Texture? free = null, extra = null;
        int count = 0;
        foreach (var t in _pool)
            if (t.InFlight == 0)
            {
                count++;
                if (free is null) free = t; else if (t != _last) extra = t;
            }
        // The pool grows while the encoder is behind. Give back what has not been needed for a while, one at a time.
        _spare = Math.Min(_spare, count);
        if (++_rents >= 300)
        {
            if (_spare > 2 && extra is not null) { _pool.Remove(extra); extra.Dispose(); }
            (_rents, _spare) = (0, PoolSize);
        }
        if (free is not null) return free;
        if (_pool.Count >= PoolSize) return null;
        var made = new Nv12Texture(_device, _width, _height);
        _pool.Add(made);
        return made;
    }

    /// <summary>Queues a frame. The same texture may be submitted again while the picture is not changing.</summary>
    public bool Submit(Nv12Texture texture, long time)
    {
        _last = texture;
        if (_waiting.Count >= MaxWaiting) return false;
        var sample = MediaFactory.MFCreateSample();
        using (var buffer = IsHardware ? MediaFactory.MFCreateDXGISurfaceBuffer(typeof(ID3D11Texture2D).GUID, texture.Texture, 0, false) : ReadBack(texture))
        {
            if (IsHardware) buffer.CurrentLength = _width * _height * 3 / 2;
            sample.AddBuffer(buffer);
        }
        sample.SampleTime = time - _epoch;
        sample.SampleDuration = _duration;
        texture.InFlight++;
        _waiting.Enqueue((texture, sample));
        Submitted++;
        Pump();
        return true;
    }

    private IMFMediaBuffer ReadBack(Nv12Texture texture)
    {
        var context = _device.ImmediateContext;
        context.CopyResource(_staging!, texture.Texture);
        var map = context.Map(_staging!, 0, MapMode.Read);
        var buffer = MediaFactory.MFCreateMemoryBuffer(_width * _height * 3 / 2);
        buffer.Lock(out nint target, out _, out _);
        for (int y = 0; y < _height * 3 / 2; y++) // chroma rows follow the luma rows at the same pitch
            Buffer.MemoryCopy((byte*)map.DataPointer + y * (long)map.RowPitch, (byte*)target + y * (long)_width, _width, _width);
        buffer.Unlock();
        buffer.CurrentLength = _width * _height * 3 / 2;
        context.Unmap(_staging!, 0);
        return buffer;
    }

    /// <summary>Hands waiting frames to the encoder and collects whatever it has finished.</summary>
    public void Pump()
    {
        if (IsHardware)
        {
            while (NextEvent() is { } type)
                switch (type)
                {
                    case MediaEventTypes.TransformNeedInput: _inputsWanted++; break;
                    case MediaEventTypes.TransformHaveOutput: Collect(); break;
                    case MediaEventTypes.TransformDrainComplete: _drained = true; break;
                }
            while (_inputsWanted > 0 && _waiting.Count > 0) { _inputsWanted--; Feed(); }
        }
        else
            while (_waiting.Count > 0) { Feed(); while (Collect()) { } }
    }

    /// <summary>
    /// Waits for <paramref name="time"/>. While frames are queued it keeps serving the encoder, because some
    /// (Intel HEVC) take one frame at a time and fall behind if only visited once per frame.
    /// </summary>
    public void PumpUntil(long time, PrecisionTimer timer)
    {
        while (IsHardware && _waiting.Count > 0 && time - Clock.Now > Clock.Second / 500)
        {
            timer.WaitUntil(Clock.Now + Clock.Second / 1000);
            Pump();
        }
        timer.WaitUntil(time);
    }

    private MediaEventTypes? NextEvent()
    {
        // Called directly because "no event yet" is the common answer, and the wrapper turns it into an exception.
        const uint noWait = 1;
        nint self = _events!.NativePointer, e;
        int hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)(*(nint**)self)[3])(self, noWait, &e);
        if (hr == NoEvents) return null;
        new Result(hr).CheckError();
        using var ev = new IMFMediaEvent(e);
        ev.Status.CheckError();
        return ev.EventType;
    }

    private void Feed()
    {
        var (texture, sample) = _waiting.Dequeue();
        _encoding.Enqueue(texture);
        using (sample) _transform.ProcessInput(0, sample, 0);
    }

    private bool Collect()
    {
        var data = new OutputDataBuffer();
        if (!IsHardware)
        {
            data.Sample = MediaFactory.MFCreateSample();
            using var buffer = MediaFactory.MFCreateMemoryBuffer(Math.Max(_transform.GetOutputStreamInfo(0).Size, _width * _height * 3 / 2));
            data.Sample.AddBuffer(buffer);
        }
        try
        {
            var result = _transform.ProcessOutput(ProcessOutputFlags.None, 1, ref data, out _);
            if (result.Code == NeedMoreInput) return false;
            if (result.Code == StreamChange)
            {
                using var type = _transform.GetOutputAvailableType(0, 0);
                _transform.SetOutputType(0, type, 0);
                return true;
            }
            result.CheckError();
            var sample = data.Sample!;
            if (_encoding.TryDequeue(out var texture)) texture.InFlight--;
            using var whole = sample.ConvertToContiguousBuffer();
            whole.Lock(out nint p, out _, out int length);
            try
            {
                var bytes = new ReadOnlySpan<byte>((void*)p, length);
                bool key = sample.GetUInt32(SampleAttributeKeys.CleanPoint, out uint clean).Success ? clean != 0 : NalUnits.HasKeyframe(bytes, IsHevc);
                if (OutputType is null && key) OutputType = Describe(bytes);
                if (OutputType is not null) _output(bytes, sample.SampleTime + _epoch, _duration, key);
            }
            finally { whole.Unlock(); }
            return true;
        }
        finally
        {
            data.Sample?.Dispose();
            data.Events?.Dispose();
        }
    }

    private IMFMediaType Describe(ReadOnlySpan<byte> firstKeyframe)
    {
        var type = _transform.GetOutputCurrentType(0);
        if (type.GetBlobSize(MediaTypeAttributeKeys.MpegSequenceHeader, out uint size).Failure || size == 0)
            type.SetBlob(MediaTypeAttributeKeys.MpegSequenceHeader, NalUnits.ParameterSets(firstKeyframe, IsHevc));
        return type;
    }

    /// <summary>Finishes every queued frame.</summary>
    public void Drain()
    {
        long giveUp = Clock.Now + 2 * Clock.Second;
        while (_waiting.Count > 0 && Clock.Now < giveUp) { Pump(); Thread.Sleep(1); }
        _transform.ProcessMessage(TMessageType.MessageNotifyEndOfStream, 0);
        _transform.ProcessMessage(TMessageType.MessageCommandDrain, 0);
        if (IsHardware) while (!_drained && Clock.Now < giveUp) { Pump(); Thread.Sleep(1); }
        else while (Collect()) { }
    }

    public void Dispose()
    {
        while (_waiting.TryDequeue(out var w)) w.Sample.Dispose();
        try { _transform.ProcessMessage(TMessageType.MessageNotifyEndStreaming, 0); } catch { }
        if (_events is not null)
            try { using var s = _transform.QueryInterfaceOrNull<IMFShutdown>(); s?.Shutdown(); } catch { }
        _events?.Dispose();
        try { if (_manager is not null) _transform.ProcessMessage(TMessageType.MessageSetD3DManager, 0); } catch { }
        _transform.Dispose();
        _manager?.Dispose();
        _staging?.Dispose();
        foreach (var t in _pool) t.Dispose();
        _pool.Clear();
    }
}

/// <summary>Just enough H.264 and HEVC parsing to spot keyframes and lift out the parameter sets.</summary>
public static class NalUnits
{
    public static bool HasKeyframe(ReadOnlySpan<byte> annexB, bool hevc)
    {
        foreach (var (start, _) in Units(annexB)) if (hevc ? (annexB[start] >> 1 & 63) is >= 16 and <= 21 : (annexB[start] & 31) == 5) return true;
        return false;
    }

    public static byte[] ParameterSets(ReadOnlySpan<byte> annexB, bool hevc)
    {
        var result = new List<byte>();
        foreach (var (start, end) in Units(annexB))
            if (hevc ? (annexB[start] >> 1 & 63) is >= 32 and <= 34 : (annexB[start] & 31) is 7 or 8)
            {
                result.AddRange([0, 0, 0, 1]);
                result.AddRange(annexB[start..end]);
            }
        return [.. result];
    }

    /// <summary>The parameter sets inside an MP4 hvcC record, with start codes. Empty if there is none.</summary>
    public static byte[] FromHvcc(ReadOnlySpan<byte> box)
    {
        int at = box.IndexOf("hvcC"u8);
        var result = new List<byte>();
        if (at < 0 || at + 27 > box.Length) return [];
        var r = box[(at + 4 + 22)..]; // fixed-size header before the lists
        int lists = r[0];
        r = r[1..];
        for (; lists > 0 && r.Length >= 3; lists--)
        {
            int count = r[1] << 8 | r[2];
            r = r[3..];
            for (; count > 0 && r.Length >= 2; count--)
            {
                int length = r[0] << 8 | r[1];
                if (r.Length < 2 + length) return [];
                result.AddRange([0, 0, 0, 1]);
                result.AddRange(r.Slice(2, length));
                r = r[(2 + length)..];
            }
        }
        return [.. result];
    }

    private static List<(int Start, int End)> Units(ReadOnlySpan<byte> d)
    {
        var units = new List<(int, int)>();
        int start = -1;
        for (int i = 0; i + 3 < d.Length;)
        {
            int next = d[i..].IndexOf((ReadOnlySpan<byte>)[0, 0, 1]);
            if (next < 0) break;
            i += next;
            int end = i > 0 && d[i - 1] == 0 ? i - 1 : i;
            if (start >= 0 && end > start) units.Add((start, end));
            start = i += 3;
        }
        if (start >= 0 && start < d.Length) units.Add((start, d.Length));
        return units;
    }
}
