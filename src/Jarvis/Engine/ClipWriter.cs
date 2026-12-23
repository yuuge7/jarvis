using Vortice.MediaFoundation;

namespace Jarvis.Engine;

/// <summary>
/// Writes already-encoded video plus freshly encoded AAC sound to an MP4. The video is not re-encoded, so
/// saving is quick and lossless. The file carries a .partial name until it is complete.
/// </summary>
public sealed unsafe class ClipWriter : IDisposable
{
    private const int AudioChunk = 1024; // one AAC frame
    internal static readonly Guid Mp4 = new("dc6cd05d-b9d0-40ef-bd35-fa622c1ab28a");

    private readonly string _path, _partial;
    private readonly IMFByteStream _stream;
    private readonly IMFSinkWriter _writer;
    private readonly AudioRing[][] _tracks;
    private readonly int _video;
    private readonly List<int> _audio = [];
    private long _start = -1, _audioFrame, _audioWritten;
    private bool _finished;

    /// <summary>End of the last frame written, on <see cref="Clock"/>.</summary>
    public long End { get; private set; }
    public long Length => _start < 0 ? 0 : End - _start;

    /// <param name="tracks">One entry per audio track. The rings inside an entry are mixed together.</param>
    public ClipWriter(string path, IMFMediaType video, params AudioRing[][] tracks) : this(path, video, tracks, 24000) { }

    /// <param name="soundRate">Bytes per second of each audio track: 12000, 16000, 20000 or 24000.</param>
    public ClipWriter(string path, IMFMediaType video, AudioRing[][] tracks, int soundRate)
    {
        (_path, _partial, _tracks) = (path, path + ".partial", tracks);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Opened as a stream, not a URL, so names containing # or % work.
        _stream = MediaFactory.MFCreateFile(FileAccessMode.MfAccessModeReadwrite, FileOpenMode.MfOpenModeDeleteIfExist, FileFlags.None, _partial);
        try
        {
            using var options = MediaFactory.MFCreateAttributes(2);
            options.Set(TranscodeAttributeKeys.TranscodeContainertype, Mp4);
            options.Set(SinkWriterAttributeKeys.DisableThrottling, 1u);
            _writer = MediaFactory.MFCreateSinkWriterFromURL(null!, _stream, options);

            _video = _writer.AddStream(video);
            _writer.SetInputMediaType(_video, video, null!); // same type in and out: pass through

            foreach (var _ in tracks)
            {
                using var aac = AudioType(AudioFormatGuids.Aac);
                aac.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)soundRate);
                aac.Set(MediaTypeAttributeKeys.AacPayloadType, 0u);
                aac.Set(MediaTypeAttributeKeys.AacAudioProfileLevelIndication, 0x29u);
                int stream = _writer.AddStream(aac);
                _audio.Add(stream);
                using var pcm = AudioType(AudioFormatGuids.Pcm);
                _writer.SetInputMediaType(stream, pcm, null!);
            }
            _writer.BeginWriting();
        }
        catch { Dispose(); throw; }
    }

    internal static IMFMediaType AudioType(Guid subtype)
    {
        var t = MediaFactory.MFCreateMediaType();
        t.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
        t.Set(MediaTypeAttributeKeys.Subtype, subtype);
        t.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)AudioRing.Rate);
        t.Set(MediaTypeAttributeKeys.AudioNumChannels, (uint)AudioRing.Channels);
        t.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u);
        if (subtype != AudioFormatGuids.Pcm) return t;
        t.Set(MediaTypeAttributeKeys.AudioBlockAlignment, (uint)AudioRing.Channels * 2);
        t.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(AudioRing.Rate * AudioRing.Channels * 2));
        t.Set(MediaTypeAttributeKeys.AllSamplesIndependent, 1u);
        return t;
    }

    /// <summary>Appends packets and the sound that goes with them. The first packet ever written must be a keyframe.</summary>
    public void Write(IReadOnlyList<Packet> packets)
    {
        for (int i = 0; i < packets.Count; i++)
        {
            var p = packets[i];
            if (_start < 0)
            {
                if (!p.IsKey) continue;
                _start = p.Time;
                _audioFrame = AudioRing.FrameAt(_start);
            }
            // A skipped frame is covered by showing the previous one longer.
            long until = i + 1 < packets.Count ? packets[i + 1].Time : p.Time + p.Duration;
            using (var sample = MakeSample(p.Bytes, p.Time - _start, until - p.Time))
            {
                sample.Set(SampleAttributeKeys.CleanPoint, p.IsKey ? 1u : 0u);
                _writer.WriteSample(_video, sample);
            }
            End = until;
            WriteSound(false);
        }
    }

    private void WriteSound(bool last)
    {
        if (_audio.Count == 0) return;
        long due = (End - _start) * AudioRing.Rate / Clock.Second;
        Span<short> chunk = stackalloc short[AudioChunk * AudioRing.Channels];
        while (due - _audioWritten >= (last ? 1 : AudioChunk))
        {
            int frames = (int)Math.Min(AudioChunk, due - _audioWritten);
            var part = chunk[..(frames * AudioRing.Channels)];
            long at = _audioWritten * Clock.Second / AudioRing.Rate, end = (_audioWritten + frames) * Clock.Second / AudioRing.Rate;
            for (int t = 0; t < _tracks.Length; t++)
            {
                part.Clear();
                foreach (var ring in _tracks[t]) ring.MixInto(_audioFrame + _audioWritten, part);
                using var sample = MakeSample(System.Runtime.InteropServices.MemoryMarshal.AsBytes(part), at, end - at);
                _writer.WriteSample(_audio[t], sample);
            }
            _audioWritten += frames;
        }
    }

    private static IMFSample MakeSample(ReadOnlySpan<byte> data, long time, long duration)
    {
        using var buffer = MediaFactory.MFCreateMemoryBuffer(data.Length);
        buffer.Lock(out nint p, out _, out _);
        data.CopyTo(new Span<byte>((void*)p, data.Length));
        buffer.Unlock();
        buffer.CurrentLength = data.Length;
        var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = time;
        sample.SampleDuration = duration;
        return sample;
    }

    /// <summary>Completes the file and gives it its real name.</summary>
    public void Finish()
    {
        if (_start < 0) throw new InvalidOperationException("Nothing was captured yet.");
        WriteSound(true);
        _writer.Finalize();
        _finished = true;
        Dispose();
        File.Move(_partial, _path);
    }

    public void Dispose()
    {
        _writer?.Dispose();
        try { _stream.Close(); } catch { /* already closed by the writer */ }
        _stream.Dispose();
        if (!_finished) try { File.Delete(_partial); } catch { }
    }
}
