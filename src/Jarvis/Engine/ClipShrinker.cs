using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;

namespace Jarvis.Engine;

/// <summary>
/// Makes a copy of a clip that fits a size limit, for chats that refuse large files. Re-encodes to H.264, which
/// plays everywhere, and mixes separate sound tracks into one, because chats only play the first.
/// </summary>
public static unsafe class ClipShrinker
{
    public readonly record struct Source(int Width, int Height, int Fps, TimeSpan Length);
    /// <param name="Bitrate">Of the picture, in bits per second.</param>
    /// <param name="Sound">Bytes per second, one of the four rates Windows' AAC encoder knows.</param>
    public readonly record struct Plan(int Width, int Height, int Fps, int Bitrate, int Sound);

    private const int FirstVideo = unchecked((int)0xFFFFFFFC), AllStreams = unchecked((int)0xFFFFFFFE), Error = 1, EndOfStream = 2, TypeChanged = 0x20;
    private const long Base = 1000 * Clock.Second; // where the copy starts on the clock; any whole second does

    /// <summary>The best picture that fits into <paramref name="bytes"/>, or null if the clip is too long for it.</summary>
    public static Plan? Fit(Source s, long bytes)
    {
        double seconds = Math.Max(0.5, s.Length.TotalSeconds), total = bytes * 0.95 * 8 / seconds;
        int sound = total > 1_500_000 ? 16000 : 12000;
        double video = Math.Min(total - sound * 8, 20_000_000);
        if (video < 250_000) return null;
        int side = Math.Min(s.Width, s.Height);
        var steps = new[] { (1440, 60), (1080, 60), (720, 60), (720, 30), (540, 30), (480, 30), (360, 30) };
        foreach (var (rows, rate) in steps)
        {
            int fps = Math.Min(rate, s.Fps);
            double scale = Math.Min(1, rows / (double)side);
            int w = Even(s.Width * scale), h = Even(s.Height * scale);
            // Below about a twentieth of a bit per pixel, fewer and cleaner pixels look better than more of them.
            if (video >= 0.05 * w * h * fps || rows == 360) return new Plan(w, h, fps, (int)video, sound);
        }
        return null;
        static int Even(double v) => Math.Max(2, (int)Math.Round(v / 2) * 2);
    }

    public static Source Inspect(string path)
    {
        using var file = Open(path);
        using var reader = MediaFactory.MFCreateSourceReaderFromByteStream(file, null!);
        using var type = reader.GetNativeMediaType(FirstVideo, 0);
        ulong size = type.GetUInt64(MediaTypeAttributeKeys.FrameSize), rate = type.GetUInt64(MediaTypeAttributeKeys.FrameRate);
        double fps = (rate >> 32) / Math.Max(1.0, (uint)rate);
        int width = (int)(size >> 32), height = (int)(uint)size;
        // HEVC frames are padded, 1088 rows for 1080. The real size is stated separately.
        if (type.GetBlobSize(Aperture, out uint length).Success && length >= 16)
        {
            var area = type.GetBlob(Aperture);
            (width, height) = (Math.Min(width, BitConverter.ToInt32(area, 8)), Math.Min(height, BitConverter.ToInt32(area, 12)));
        }
        return new Source(width, height, new[] { 30, 60, 120 }.MinBy(f => Math.Abs(f - fps)),
            ClipLibrary.ReadLength(path) ?? throw new InvalidOperationException("This clip can't be read."));
    }

    /// <summary>Writes the copy to <paramref name="target"/>. Its size never exceeds <paramref name="bytes"/>.</summary>
    public static void Shrink(string source, string target, long bytes, IProgress<double>? progress, CancellationToken cancel)
    {
        var info = Inspect(source);
        var plan = Fit(info, bytes) ?? throw new InvalidOperationException("This clip is too long for that size. Trim it first, or pick a larger size.");
        var sound = ReadSound(source, info.Length, cancel);
        double budget = bytes;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            using var ring = new PacketRing(long.MaxValue / 4, 1 << 20);
            using var type = Encode(source, info, plan, ring, progress, cancel);
            using var all = ring.Take(0, long.MaxValue);
            // Encoders treat the rate as a wish and overshoot on busy pictures. Then plan for less, which also shrinks the picture.
            long picture = all.Packets.Sum(p => (long)p.Length), rest = (long)(plan.Sound * info.Length.TotalSeconds * 1.05) + all.Packets.Count * 24L + 20_000;
            Log.Write($"Shrink: {plan.Width}x{plan.Height} at {plan.Fps} fps, {plan.Bitrate / 1000} kbit/s asked, {(picture + rest) / 1e6:0.0} of {bytes / 1e6:0.0} MB");
            if (picture + rest <= bytes)
            {
                Disk.Require(target, bytes);
                using (var writer = new ClipWriter(target, type, sound.Count > 0 ? [[.. sound]] : [], plan.Sound)) { writer.Write(all.Packets); writer.Finish(); }
                if (new FileInfo(target).Length <= bytes) return;
                File.Delete(target);
            }
            budget *= Math.Clamp((double)bytes / (picture + rest) * 0.95, 0.3, 0.9);
            if (Fit(info, (long)budget) is not { } less) break;
            plan = less;
        }
        throw new InvalidOperationException("This clip could not be made small enough. Pick a larger size.");
    }

    private static IMFMediaType Encode(string source, Source info, Plan plan, PacketRing ring, IProgress<double>? progress, CancellationToken cancel)
    {
        var display = Display.All().FirstOrDefault() ?? throw new InvalidOperationException("No graphics adapter is available.");
        using var device = ReplayEngine.CreateDevice(display.AdapterLuid);
        using var manager = MediaFactory.MFCreateDXGIDeviceManager();
        manager.ResetDevice(device).CheckError();
        using var reader = Reader(source, manager);
        var (width, height, stride) = Webcam.Layout(reader);

        (width, height) = (Math.Min(width, info.Width), Math.Min(height, info.Height));

        using var renderer = new FrameRenderer(device, plan.Width, plan.Height);
        using var encoder = VideoEncoder.Create(device, plan.Width, plan.Height, plan.Fps, plan.Bitrate, ring.Add, keyframeSeconds: 4);
        using var timer = new PrecisionTimer();
        ID3D11Texture2D? frame = null;
        try
        {
            long last = -1;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                using var sample = reader.ReadSample(FirstVideo, 0, out _, out var flags, out long time);
                if (((int)flags & Error) != 0) throw new InvalidOperationException("The clip is damaged.");
                if (((int)flags & EndOfStream) != 0) break;
                if (((int)flags & TypeChanged) != 0) { (width, height, stride) = Webcam.Layout(reader); (width, height) = (Math.Min(width, info.Width), Math.Min(height, info.Height)); }
                if (sample is null) continue;
                long index = (long)(time * (double)plan.Fps / Clock.Second + 0.01); // 60 to 30 fps keeps every other frame
                if (index <= last) continue;
                last = index;

                using (var buffer = sample.GetBufferByIndex(0))
                    if (buffer.QueryInterfaceOrNull<IMFDXGIBuffer>() is { } onGpu)
                        using (onGpu)
                        using (var texture = new ID3D11Texture2D(onGpu.GetResource(typeof(ID3D11Texture2D).GUID)))
                        {
                            Prepare(texture.Description.Format);
                            // Decoders round the height up to a multiple of 16; only copy the real picture.
                            device.ImmediateContext.CopySubresourceRegion(frame!, 0, 0, 0, 0, texture, (uint)onGpu.SubresourceIndex, new Vortice.Mathematics.Box(0, 0, 0, width, height, 1));
                        }
                    else
                    {
                        Prepare(Format.B8G8R8A8_UNorm);
                        Upload(sample);
                    }

                long giveUp = Clock.Now + 10 * Clock.Second;
                Nv12Texture? target;
                while ((target = encoder.Rent()) is null)
                {
                    if (Clock.Now > giveUp) throw new InvalidOperationException("The video encoder stopped responding.");
                    timer.WaitUntil(Clock.Now + Clock.Second / 4000);
                    encoder.Pump();
                }
                renderer.Render(frame!, ModeRotation.Identity, null, default, target);
                encoder.Submit(target, Base + index * Clock.Second / plan.Fps);
                progress?.Report(Math.Min(1, time / (double)Math.Max(1, info.Length.Ticks)));
            }
        }
        finally { frame?.Dispose(); }

        void Prepare(Format format)
        {
            if (frame is not null && frame.Description is var d && d.Width == width && d.Height == height && d.Format == format) return;
            frame?.Dispose();
            frame = device.CreateTexture2D(new Texture2DDescription(format, (uint)width, (uint)height, 1, 1, BindFlags.ShaderResource));
        }

        void Upload(IMFSample sample)
        {
            using var buffer = sample.ConvertToContiguousBuffer();
            buffer.Lock(out nint data, out _, out int length);
            try
            {
                int pitch = Math.Abs(stride);
                if (length < pitch * (height - 1) + width * 4) throw new InvalidOperationException("The clip is damaged.");
                if (stride > 0) device.ImmediateContext.UpdateSubresource(frame!, 0, null, data, (uint)pitch, 0);
                else
                    for (int y = 0; y < height; y++) // stored bottom up
                        device.ImmediateContext.UpdateSubresource(frame!, 0, new Vortice.Mathematics.Box(0, y, 0, width, y + 1, 1), data + (nint)pitch * (height - 1 - y), (uint)pitch, 0);
            }
            finally { buffer.Unlock(); }
        }
        encoder.Drain();
        return encoder.OutputType ?? throw new InvalidOperationException("The clip has no pictures.");
    }

    /// <summary>Decodes on the GPU, or on the processor if the driver will not.</summary>
    private static IMFSourceReader Reader(string source, IMFDXGIDeviceManager manager)
    {
        foreach (bool gpu in new[] { true, false })
        {
            using var options = MediaFactory.MFCreateAttributes(3);
            options.Set(ConvertVideo, 1u);
            if (gpu) { options.Set(D3DManager, manager); options.Set(HardwareTransforms, 1u); }
            using var file = Open(source); // the reader keeps its own hold on it
            var reader = MediaFactory.MFCreateSourceReaderFromByteStream(file, options);
            try
            {
                reader.SetStreamSelection(AllStreams, false);
                reader.SetStreamSelection(FirstVideo, true);
                using var rgb = MediaFactory.MFCreateMediaType();
                rgb.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                rgb.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32);
                reader.SetCurrentMediaType(FirstVideo, rgb);
                return reader;
            }
            catch (SharpGen.Runtime.SharpGenException e)
            {
                reader.Dispose();
                Log.Write($"Shrink: {(gpu ? "GPU" : "processor")} can't decode this clip: {e.Message}");
            }
        }
        throw new InvalidOperationException("This PC can't read the clip's video. HEVC clips need the HEVC Video Extensions from the Microsoft Store.");
    }

    /// <summary>Decodes every sound track, one ring each, which the writer then mixes.</summary>
    private static List<AudioRing> ReadSound(string source, TimeSpan length, CancellationToken cancel)
    {
        using var file = Open(source);
        using var reader = MediaFactory.MFCreateSourceReaderFromByteStream(file, null!);
        var tracks = new List<int>();
        for (int i = 0; ; i++)
            try
            {
                using var t = reader.GetNativeMediaType(i, 0);
                if (t.GetGUID(MediaTypeAttributeKeys.MajorType) == MediaTypeGuids.Audio) tracks.Add(i);
            }
            catch (SharpGen.Runtime.SharpGenException) { break; /* no more streams */ }

        var rings = new List<AudioRing>();
        foreach (int track in tracks)
        {
            reader.SetStreamSelection(AllStreams, false);
            reader.SetStreamSelection(track, true);
            reader.SetCurrentPosition(0);
            using (var pcm = ClipWriter.AudioType(AudioFormatGuids.Pcm)) reader.SetCurrentMediaType(track, pcm);
            var ring = new AudioRing((int)Math.Ceiling(length.TotalSeconds) + 2);
            long next = long.MinValue;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                using var sample = reader.ReadSample(track, 0, out _, out var flags, out long time);
                if (((int)flags & (Error | EndOfStream)) != 0) break;
                if (sample is null) continue;
                long at = AudioRing.FrameAt(Base + time);
                if (Math.Abs(at - next) > AudioRing.Rate / 500) next = at; // rounded times must not nibble at the sound
                using var buffer = sample.ConvertToContiguousBuffer();
                buffer.Lock(out nint data, out _, out int size);
                try { ring.Write(next, new ReadOnlySpan<short>((void*)data, size / 2)); }
                finally { buffer.Unlock(); }
                next += size / 2 / AudioRing.Channels;
            }
            rings.Add(ring);
        }
        return rings;
    }

    private static IMFByteStream Open(string path) => MediaFactory.MFCreateFile(FileAccessMode.MfAccessModeRead, FileOpenMode.MfOpenModeFailIfNotExist, FileFlags.None, path);

    private static readonly Guid ConvertVideo = new("0f81da2c-b537-4672-a8b2-a681b17307a3"), D3DManager = new("ec822da2-e1e9-4b29-a0d8-563c719f5269"),
        HardwareTransforms = new("a634a91c-822b-41b9-a494-4de4643612b0"), Aperture = new("d7388766-18fe-48c6-a177-ee894867c8c4");
}
