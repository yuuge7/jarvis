using System.Windows.Threading;
using Jarvis.Engine;

namespace Jarvis;

/// <summary>
/// Listens for the taught phrases and carries them out. The microphone is open only while voice commands are on and at
/// least one phrase is taught. Lives on the UI thread; listening happens elsewhere.
/// </summary>
public sealed class VoiceControl : IDisposable
{
    private readonly Recorder _recorder;
    private readonly Dispatcher _ui;
    private SpeechListener? _listener;
    private (string?, Match, int)? _running;
    private int _version;
    private bool _paused, _closed;

    public Dictionary<VoiceCommand, Phrase> Taught { get; } = Phrases.Load();
    public bool IsListening => _listener is not null;
    public string? Problem => _listener?.Problem;
    public (VoiceCommand Command, DateTime When)? Last { get; private set; }

    public event Action? Changed;

    public VoiceControl(Recorder recorder, Dispatcher ui)
    {
        (_recorder, _ui) = (recorder, ui);
        recorder.Changed += Refresh;
        Refresh();
    }

    /// <summary>Remembers a phrase, or forgets it if <paramref name="phrase"/> is null.</summary>
    public void Teach(VoiceCommand command, Phrase? phrase)
    {
        var next = new Dictionary<VoiceCommand, Phrase>(Taught);
        if (phrase is null) next.Remove(command); else next[command] = phrase;
        Phrases.Save(next); // may throw; nothing has changed then
        if (phrase is null) Taught.Remove(command); else Taught[command] = phrase;
        _version++;
        Refresh();
        Changed?.Invoke();
    }

    /// <summary>Stops reacting while a phrase is being taught.</summary>
    public void Pause(bool paused) { _paused = paused; Refresh(); }

    private void Refresh()
    {
        var s = _recorder.Settings;
        (string?, Match, int)? wanted = s.Voice && Taught.Count > 0 && !_paused && !_closed ? (s.MicrophoneId, s.VoiceMatch, _version) : null;
        if (wanted == _running) return;
        _running = wanted;
        if (_listener is { } old) { _listener = null; Task.Run(old.Dispose); }
        if (wanted is null) return;

        var spotter = new CommandSpotter(Taught.ToDictionary(p => p.Key, p => p.Value.Takes), s.VoiceMatch);
        SpeechListener? mine = null;
        _listener = mine = new SpeechListener(s.MicrophoneId, (_, vector) =>
        {
            if (spotter.Next(vector) is not { } command) return;
            _ui.BeginInvoke(() =>
            {
                if (_listener != mine) return; // switched off meanwhile
                Log.Write($"Voice command: {command}");
                Last = (command, DateTime.Now);
                _recorder.Do(command);
                Changed?.Invoke();
            });
        });
    }

    public void Dispose()
    {
        _closed = true;
        _recorder.Changed -= Refresh;
        _listener?.Dispose();
        _listener = null;
    }
}
