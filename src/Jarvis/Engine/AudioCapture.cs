using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Jarvis.Engine;

/// <summary>
/// Streams one audio device, usually into an <see cref="AudioRing"/>. Follows the Windows default device,
/// and reconnects when a headset is unplugged or the format changes.
/// </summary>
public sealed class AudioCapture : IDisposable
{
    /// <summary>Takes sound as it arrives. <paramref name="frame"/> counts samples per channel on <see cref="Clock"/>.</summary>
    public delegate void Sink(long frame, ReadOnlySpan<short> samples);

    private readonly Sink _sink;
    private readonly int _rate, _channels;
    private readonly bool _loopback;
    private readonly string? _deviceId;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _stop = new(false, 0);

    /// <summary>Null while working, otherwise why there is no sound.</summary>
    public volatile string? Problem;

    /// <summary>Volume: 0 is silent, 1 is unchanged, more is boost. Takes effect at once.</summary>
    public volatile float Gain = 1;

    /// <summary>Virtual key that must be held for sound to get through, 0 for always on, or -1 for never.</summary>
    public volatile int TalkKey;

    /// <param name="deviceId">A specific device, or null to follow the default.</param>
    public AudioCapture(AudioRing ring, bool loopback, string? deviceId)
        : this(loopback ? "System audio" : "Microphone", ring.Write, AudioRing.Rate, AudioRing.Channels, loopback, deviceId) { }

    /// <param name="rate">Windows converts to this, whatever the device runs at.</param>
    public AudioCapture(string name, Sink sink, int rate, int channels, bool loopback, string? deviceId)
    {
        (_sink, _rate, _channels, _loopback, _deviceId) = (sink, rate, channels, loopback, deviceId);
        _thread = new Thread(Run) { IsBackground = true, Name = name, Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private void Run()
    {
        string? last = null;
        while (!_stop.IsSet)
        {
            try { Stream(); }
            catch (Exception e)
            {
                Problem = _loopback ? "No system sound: Windows has no working playback device." : "No microphone found, or Windows is blocking access to it.";
                if (e.Message != last) Log.Write($"{_thread.Name}: {e.Message}");
                last = e.Message;
                _stop.Wait(1000);
            }
        }
    }

    private MMDevice Open(MMDeviceEnumerator devices)
    {
        if (_deviceId is not null)
            try
            {
                var chosen = devices.GetDevice(_deviceId);
                if (chosen.State == DeviceState.Active) return chosen;
                chosen.Dispose();
            }
            catch { /* unplugged: fall back to the default */ }
        return devices.GetDefaultAudioEndpoint(_loopback ? DataFlow.Render : DataFlow.Capture, Role.Console);
    }

    private unsafe void Stream()
    {
        using var devices = new MMDeviceEnumerator();
        using var device = Open(devices);
        using var client = device.AudioClient;
        var flags = AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality;
        if (_loopback) flags |= AudioClientStreamFlags.Loopback;
        client.Initialize(AudioClientShareMode.Shared, flags, Clock.Second / 2, 0, new WaveFormat(_rate, 16, _channels), Guid.Empty);
        using var capture = client.AudioCaptureClient;
        client.Start();
        Problem = null;
        Log.Write($"{_thread.Name}: {device.FriendlyName}");

        short[] samplesOut = [];
        long talkUntil = 0;
        long next = long.MinValue, checkAt = Clock.Now + Clock.Second;
        try
        {
            // Windows holds half a second, so there is no rush, unless a key decides from when on sound counts.
            while (!_stop.Wait(TalkKey > 0 ? 10 : 50))
            {
                // Keep listening briefly after the key is let go, so the last word is not clipped.
                if (TalkKey > 0 && (GetAsyncKeyState(TalkKey) & 0x8000) != 0) talkUntil = Clock.Now + Clock.Second / 4;
                float gain = TalkKey != 0 && Clock.Now > talkUntil ? 0 : Gain;
                while (capture.GetNextPacketSize() > 0)
                {
                    nint data = capture.GetBuffer(out int frames, out var state, out _, out long time);
                    if ((state & AudioClientBufferFlags.TimestampError) != 0 || time <= 0)
                        time = Clock.Now - frames * Clock.Second / _rate;

                    // Packets normally follow on from each other. Re-anchor to the clock only after a
                    // real gap, so timestamp jitter never cuts into the sound.
                    long at = time / Clock.Second * _rate + time % Clock.Second * _rate / Clock.Second;
                    if (next == long.MinValue || Math.Abs(at - next) > _rate / 25) next = at;

                    int samples = frames * _channels;
                    if ((state & AudioClientBufferFlags.Silent) == 0 && gain == 1) _sink(next, new ReadOnlySpan<short>((void*)data, samples));
                    else
                    {
                        if (samplesOut.Length < samples) samplesOut = new short[samples];
                        bool silent = gain == 0 || (state & AudioClientBufferFlags.Silent) != 0;
                        for (int i = 0; i < samples; i++)
                            samplesOut[i] = silent ? (short)0 : (short)Math.Clamp(((short*)data)[i] * gain, short.MinValue, short.MaxValue);
                        _sink(next, samplesOut.AsSpan(0, samples));
                    }
                    next += frames;
                    capture.ReleaseBuffer(frames);
                }

                if (Clock.Now < checkAt) continue;
                checkAt = Clock.Now + Clock.Second;
                using var wanted = Open(devices);
                if (wanted.ID != device.ID) return; // default device changed: reconnect
            }
        }
        finally { try { client.Stop(); } catch { /* device already gone */ } }
    }

    [System.Runtime.InteropServices.DllImport("user32")] private static extern short GetAsyncKeyState(int key);

    public void Dispose()
    {
        _stop.Set();
        _thread.Join(3000);
    }
}
