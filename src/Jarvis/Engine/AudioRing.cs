namespace Jarvis.Engine;

/// <summary>
/// The last N seconds of 48 kHz stereo sound, addressed by absolute sample position on <see cref="Clock"/>.
/// Any stretch nobody wrote reads back as silence, which is what WASAPI loopback needs: it sends nothing
/// at all while the PC is quiet.
/// </summary>
/// <param name="mono">Expects both sides to be the same, as from most microphones, and then takes half the memory. Real stereo works too.</param>
public sealed class AudioRing(int seconds, bool mono = false)
{
    public const int Rate = 48000, Channels = 2;

    private readonly Lock _lock = new();
    private readonly int _capacity = seconds * Rate;
    private short[] _data = []; // made on first use: long replays need hundreds of MB, and the microphone may be off
    private int _sides = mono ? 1 : Channels; // samples kept per frame
    private long _end = long.MinValue; // one past the newest frame written
    private long _begin;               // oldest frame that has ever been written

    public static long FrameAt(long time) => time / Clock.Second * Rate + time % Clock.Second * Rate / Clock.Second;

    public void Write(long frame, ReadOnlySpan<short> samples)
    {
        int count = samples.Length / Channels;
        if (count == 0) return;
        lock (_lock)
        {
            if (_sides == 1 && !SameSides(samples)) Widen();
            if (_data.Length == 0) _data = new short[_capacity * _sides];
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
                int at = (int)(f % _capacity) * _sides;
                for (int c = 0; c < Channels; c++)
                    mix[i * Channels + c] = (short)Math.Clamp(mix[i * Channels + c] + _data[at + c % _sides], short.MinValue, short.MaxValue);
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
                for (long f = a; f < b; f += skip) max = Math.Max(max, Math.Abs((int)_data[(int)(f % _capacity) * _sides]));
                peaks[i] = Math.Max(peaks[i], max / 32768f);
            }
        }
    }

    private void Fill(long frame, int count, ReadOnlySpan<short> samples)
    {
        for (int done = 0; done < count;)
        {
            int at = (int)((frame + done) % _capacity), n = Math.Min(count - done, _capacity - at);
            var target = _data.AsSpan(at * _sides, n * _sides);
            if (samples.IsEmpty) target.Clear();
            else if (_sides == Channels) samples.Slice(done * Channels, n * Channels).CopyTo(target);
            else for (int i = 0; i < n; i++) target[i] = samples[(done + i) * Channels];
            done += n;
        }
    }

    private static bool SameSides(ReadOnlySpan<short> samples)
    {
        for (int i = 0; i + 1 < samples.Length; i += Channels) if (samples[i] != samples[i + 1]) return false;
        return true;
    }

    private void Widen()
    {
        var narrow = _data;
        _sides = Channels;
        if (narrow.Length == 0) return;
        _data = new short[_capacity * Channels];
        for (int i = 0; i < narrow.Length; i++) _data[i * 2] = _data[i * 2 + 1] = narrow[i];
    }
}
