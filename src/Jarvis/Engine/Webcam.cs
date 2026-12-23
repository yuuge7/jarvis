using System.Runtime.InteropServices;
using Vortice.MediaFoundation;

namespace Jarvis.Engine;

/// <summary>The newest picture from somewhere, as 32-bit BGR rows from the top. Lock <see cref="Gate"/> to read it.</summary>
public sealed class LivePicture
{
    public readonly Lock Gate = new();
    public byte[] Pixels { get; private set; } = [];
    public int Width { get; private set; }
    public int Height { get; private set; }
    /// <summary>Goes up with every picture. Zero while there is none.</summary>
    public int Version => Volatile.Read(ref _version);

    private byte[] _next = [];
    private int _version, _count;

    /// <param name="pitch">Bytes from one row to the next, negative if the picture is stored bottom up.</param>
    public unsafe void Set(byte* top, int pitch, int width, int height, bool mirror)
    {
        int row = width * 4;
        if (_next.Length != row * height) _next = new byte[row * height];
        for (int y = 0; y < height; y++)
        {
            var target = _next.AsSpan(y * row, row);
            new ReadOnlySpan<byte>(top + (long)y * pitch, row).CopyTo(target);
            if (mirror) MemoryMarshal.Cast<byte, uint>(target).Reverse();
        }
        lock (Gate)
        {
            (Pixels, _next) = (_next, Pixels);
            (Width, Height) = (width, height);
            Volatile.Write(ref _version, ++_count);
        }
    }

    public void Clear() { lock (Gate) Volatile.Write(ref _version, 0); }
}

/// <summary>
/// Reads one camera from construction until Dispose, which also switches the camera and its light off.
/// Reconnects if the camera is unplugged or another app lets go of it.
/// </summary>
public sealed class Webcam : IDisposable
{
    public sealed record Device(string Id, string Name);

    public LivePicture Picture { get; } = new();
    /// <summary>Null while working, otherwise why there is no picture.</summary>
    public volatile string? Problem;
    /// <summary>Flips the picture left to right, like looking in a mirror.</summary>
    public volatile bool Mirror;

    private readonly string? _id;
    private readonly int _height;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _stop = new();

    /// <param name="id">A specific camera, or null for the first one, real cameras before virtual ones.</param>
    /// <param name="height">Rows of picture needed. The camera runs at the smallest size that has them, which saves processor time.</param>
    public Webcam(string? id, int height, bool mirror)
    {
        (_id, _height, Mirror) = (id, height, mirror);
        _thread = new Thread(Run) { IsBackground = true, Name = "Webcam", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    /// <summary>Lists cameras without switching any on.</summary>
    public static List<Device> All()
    {
        using var found = MediaFactory.MFEnumVideoDeviceSources();
        return Sorted(found).Select(a => new Device(a.GetString(Link), a.GetString(FriendlyName))).ToList();
    }

    private static IEnumerable<IMFActivate> Sorted(IEnumerable<IMFActivate> cameras) =>
        cameras.OrderBy(a => a.GetUInt32(IsPhysical, out uint physical).Success && physical != 0 ? 0 : 1);

    private void Run()
    {
        string? last = null;
        while (!_stop.IsSet)
        {
            try { Stream(); }
            catch (Exception e)
            {
                Problem = (uint)e.HResult switch
                {
                    0x80070005 => "Windows is blocking the webcam. Allow desktop apps in Settings > Privacy > Camera",
                    0xC00D3704 or 0xC00D3EA3 or 0x800705AA or 0x80070020 => "Another app is using the webcam",
                    _ => e is InvalidOperationException ? e.Message : "The webcam stopped responding",
                };
                if (e.Message != last) Log.Write($"Webcam: {e.Message}");
                last = e.Message;
            }
            Picture.Clear(); // a frozen face is worse than none
            _stop.Wait(2000);
        }
    }

    private unsafe void Stream()
    {
        using var found = MediaFactory.MFEnumVideoDeviceSources();
        var cameras = Sorted(found).ToList();
        int at = Pick([.. cameras.Select(a => a.GetString(Link))], _id);
        if (at < 0) throw new InvalidOperationException(_id is null ? "No webcam found" : "The webcam you chose is not connected");
        var chosen = cameras[at];
        string name = chosen.GetString(FriendlyName);
        using var source = chosen.ActivateObject<IMFMediaSource>();
        try
        {
            using var options = MediaFactory.MFCreateAttributes(1);
            options.Set(ConvertVideo, 1u);
            using var reader = MediaFactory.MFCreateSourceReaderFromMediaSource(source, options);
            reader.SetStreamSelection(AllStreams, false);
            reader.SetStreamSelection(FirstVideo, true);
            string mode = Choose(reader);
            using (var wanted = MediaFactory.MFCreateMediaType())
            {
                wanted.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                wanted.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32);
                reader.SetCurrentMediaType(FirstVideo, wanted);
            }
            var (width, height, stride) = Layout(reader);
            Log.Write($"Webcam: {name}, {mode}");

            while (!_stop.IsSet)
            {
                using var sample = reader.ReadSample(FirstVideo, 0, out _, out var flags, out _);
                if (((int)flags & (Error | EndOfStream)) != 0) throw new IOException("The camera went away.");
                if (((int)flags & TypeChanged) != 0) (width, height, stride) = Layout(reader);
                if (sample is null) continue;
                using var buffer = sample.ConvertToContiguousBuffer();
                buffer.Lock(out nint data, out _, out int length);
                try
                {
                    int pitch = Math.Abs(stride);
                    if (length < pitch * (height - 1) + width * 4) continue; // cameras may send a broken picture while they warm up
                    byte* top = (byte*)data + (stride < 0 ? (long)pitch * (height - 1) : 0);
                    Picture.Set(top, stride, width, height, Mirror);
                }
                finally { buffer.Unlock(); }
                Problem = null;
            }
        }
        finally { try { source.Shutdown(); chosen.ShutdownObject(); } catch { /* already unplugged */ } }
    }

    /// <summary>Which camera to switch on, or -1 for none. Never another one than the user chose.</summary>
    internal static int Pick(List<string> cameras, string? id) => id is null ? cameras.Count > 0 ? 0 : -1 : cameras.IndexOf(id);

    /// <summary>Picks the camera's own format: fluent, large enough, not cropped, and otherwise as small as possible.</summary>
    private string Choose(IMFSourceReader reader)
    {
        var modes = new List<(int Index, int Width, int Height, double Fps, int Format)>();
        try
        {
            for (int i = 0; ; i++)
            {
                using var t = reader.GetNativeMediaType(FirstVideo, i);
                ulong size = t.GetUInt64(MediaTypeAttributeKeys.FrameSize), rate = t.GetUInt64(MediaTypeAttributeKeys.FrameRate);
                int format = Array.IndexOf(Formats, t.GetGUID(MediaTypeAttributeKeys.Subtype));
                if (format >= 0) modes.Add((i, (int)(size >> 32), (int)(uint)size, (rate >> 32) / Math.Max(1.0, (uint)rate), format));
            }
        }
        catch (SharpGen.Runtime.SharpGenException) { /* no more formats */ }
        if (modes.Count == 0) return "its usual format"; // let Windows work it out
        var best = Best(modes, _height);
        using (var type = reader.GetNativeMediaType(FirstVideo, best.Index)) reader.SetCurrentMediaType(FirstVideo, type);
        return $"{best.Width}x{best.Height} at {best.Fps:0} fps";
    }

    internal static (int Index, int Width, int Height, double Fps, int Format) Best(List<(int Index, int Width, int Height, double Fps, int Format)> modes, int height)
    {
        var largest = modes.MaxBy(m => m.Width * m.Height);
        double shape = largest.Width / (double)largest.Height;
        return modes.OrderBy(m => m.Fps < 24).ThenBy(m => m.Height < height).ThenBy(m => Math.Abs(m.Width / (double)m.Height - shape) > 0.05)
            .ThenBy(m => m.Height < height ? -m.Height : m.Width * m.Height).ThenBy(m => Math.Abs(m.Fps - 30)).ThenBy(m => m.Format).First();
    }

    internal static (int Width, int Height, int Stride) Layout(IMFSourceReader reader)
    {
        using var t = reader.GetCurrentMediaType(FirstVideo);
        ulong size = t.GetUInt64(MediaTypeAttributeKeys.FrameSize);
        int width = (int)(size >> 32), height = (int)(uint)size;
        return (width, height, t.GetUInt32(MediaTypeAttributeKeys.DefaultStride, out uint stride).Success && stride != 0 ? (int)stride : width * 4);
    }

    private const int FirstVideo = unchecked((int)0xFFFFFFFC), AllStreams = unchecked((int)0xFFFFFFFE), Error = 1, EndOfStream = 2, TypeChanged = 0x20;
    private static readonly Guid Link = new("58f0aad8-22bf-4f8a-bb3d-d2c4978c6e2f"), FriendlyName = new("60d0e559-52f8-4fa2-bbce-acdb34a8ec01"),
        IsPhysical = new("de7046ba-54d6-4487-a2a4-ec7c0d1bd163"), ConvertVideo = new("0f81da2c-b537-4672-a8b2-a681b17307a3");
    private static readonly Guid[] Formats = [VideoFormatGuids.NV12, VideoFormatGuids.YUY2, VideoFormatGuids.Mjpg, VideoFormatGuids.I420, VideoFormatGuids.Rgb32, VideoFormatGuids.Rgb24];

    public void Dispose()
    {
        _stop.Set();
        if (!_thread.Join(4000)) Log.Write("Webcam: slow to stop.");
    }
}
