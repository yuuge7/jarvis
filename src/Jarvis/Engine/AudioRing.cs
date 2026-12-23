namespace Jarvis.Engine;

/// <summary>
/// The last N seconds of 48 kHz stereo sound, addressed by absolute sample position on <see cref="Clock"/>.
/// Any stretch nobody wrote reads back as silence, which is what WASAPI loopback needs: it sends nothing
/// at all while the PC is quiet.
/// </summary>
public sealed class AudioRing(int seconds)
{
    public const int Rate = 48000, Channels = 2;

    private readonly Lock _lock = new();
    private readonly int _capacity = seconds * Rate;
    private short[] _data = []; // made on first use: long replays need hundreds of MB, and the microphone may be off
    private long _end = long.MinValue; // one past the newest frame written
    private long _begin;               // oldest frame that has ever been written

    public static long FrameAt(long time) => time / Clock.Second * Rate + time % Clock.Second * Rate / Clock.Second;

    public void Write(long frame, ReadOnlySpan<short> samples)
    {
        int count = samples.Length / Channels;
        if (count == 0) return;
        lock (_lock)
        {
            if (_data.Length == 0) _data = new short[_capacity * Channels];
            if (_end == long.MinValue || frame - _end >= _capacity) { Array.Clear(_data); _begin = _end = frame; }
            else if (frame > _end) Fill(_end, (int)(frame - _end), default);
            Fill(frame, count, samples);
            _end = Math.Max(_end, frame + count);
        }
    }

    /// <summary>Adds this ring's sound onto <paramref name="mix"/>, clipping rather than wrapping.</summary>
    public void MixInto(long frame, Span<short> mix)
    {
        lock (_lock)
        {
            if (_end == long.MinValue) return;
            long oldest = Math.Max(_begin, _end - _capacity);
            for (int i = 0; i < mix.Length / Channels; i++)
            {
                long f = frame + i;
                if (f < oldest || f >= _end) continue;
                int at = (int)(f % _capacity) * Channels;
                for (int c = 0; c < Channels; c++)
                    mix[i * Channels + c] = (short)Math.Clamp(mix[i * Channels + c] + _data[at + c], short.MinValue, short.MaxValue);
            }
        }
    }

    /// <summary>True if any sound was written at or after <paramref name="frame"/>.</summary>
    public bool HasSince(long frame) { lock (_lock) return _end > frame; }

    /// <summary>Loudest sample (0 to 1) in each of <paramref name="peaks"/>.Length equal slices. Drives the strip in the window.</summary>
    public void AddPeaks(long fromFrame, long toFrame, float[] peaks)
    {
        lock (_lock)
        {
            if (_end == long.MinValue) return;
            long oldest = Math.Max(_begin, _end - _capacity);
            double step = (toFrame - fromFrame) / (double)peaks.Length;
            for (int i = 0; i < peaks.Length; i++)
            {
                long a = Math.Max(oldest, fromFrame + (long)(i * step)), b = Math.Min(_end, fromFrame + (long)((i + 1) * step));
                int max = 0;
                long skip = Math.Max(7, (b - a) / 500) | 1; // enough samples to look right without reading minutes of sound ten times a second
                for (long f = a; f < b; f += skip) max = Math.Max(max, Math.Abs((int)_data[(int)(f % _capacity) * Channels]));
                peaks[i] = Math.Max(peaks[i], max / 32768f);
            }
        }
    }

    private void Fill(long frame, int count, ReadOnlySpan<short> samples)
    {
        for (int done = 0; done < count;)
        {
            int at = (int)((frame + done) % _capacity), n = Math.Min(count - done, _capacity - at);
            var target = _data.AsSpan(at * Channels, n * Channels);
            if (samples.IsEmpty) target.Clear(); else samples.Slice(done * Channels, n * Channels).CopyTo(target);
            done += n;
        }
    }
}
