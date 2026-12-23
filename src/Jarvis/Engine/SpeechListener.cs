using System.Collections.Concurrent;

namespace Jarvis.Engine;

/// <summary>Opens a microphone and hands over its sound with the matching <see cref="SpeechFeatures"/>, on its own thread.</summary>
public sealed class SpeechListener : IDisposable
{
    public delegate void Heard(ReadOnlySpan<short> chunk, float[] vector);

    private readonly BlockingCollection<short[]> _sound = new(50);
    private readonly AudioCapture? _microphone;
    private readonly Thread _thread;
    private readonly Heard _heard;
    private short[] _filling = new short[SpeechFeatures.Chunk];
    private int _filled, _silent;
    private volatile string? _problem;

    /// <summary>Gets to deliver the sound in place of a microphone. For checks.</summary>
    internal static Action<AudioCapture.Sink>? StandIn;

    /// <summary>Null while working, otherwise why nothing is heard.</summary>
    public string? Problem => _problem ?? _microphone?.Problem ?? (Volatile.Read(ref _silent) > 40 ? "This microphone sends only silence. Choose another one, or check its mute switch." : null);

    /// <param name="deviceId">A specific microphone, or null for the Windows default.</param>
    public SpeechListener(string? deviceId, Heard heard)
    {
        _heard = heard;
        _thread = new Thread(Run) { IsBackground = true, Name = "Voice", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
        if (StandIn is { } standIn) standIn(Take);
        else _microphone = new AudioCapture("Voice microphone", Take, SpeechFeatures.Rate, 1, false, deviceId);
    }

    private void Take(long frame, ReadOnlySpan<short> samples)
    {
        while (!samples.IsEmpty)
        {
            int n = Math.Min(samples.Length, _filling.Length - _filled);
            samples[..n].CopyTo(_filling.AsSpan(_filled));
            samples = samples[n..];
            if ((_filled += n) < _filling.Length) return;
            // Virtual and muted devices send nothing but zeros. A real one always has some noise.
            _silent = _filling.AsSpan().ContainsAnyExceptInRange<short>(-2, 2) ? 0 : _silent + 1;
            if (!_sound.IsAddingCompleted) _sound.TryAdd(_filling); // if the PC is so busy that four seconds are waiting, drop some
            (_filling, _filled) = (new short[SpeechFeatures.Chunk], 0);
        }
    }

    private void Run()
    {
        try
        {
            using var features = new SpeechFeatures();
            foreach (var chunk in _sound.GetConsumingEnumerable()) _heard(chunk, features.Next(chunk));
        }
        catch (Exception e)
        {
            Log.Write($"Voice: {e}");
            _problem = "Voice commands stopped working. Details are in the log.";
        }
    }

    /// <summary>Lets go of the microphone. Must not be called from the callback.</summary>
    public void Dispose()
    {
        _microphone?.Dispose();
        _sound.CompleteAdding();
        _thread.Join(3000);
    }
}
