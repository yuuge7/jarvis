using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Jarvis.Engine;

namespace Jarvis;

/// <summary>Learns the phrase for one voice command: say it three times, then try it out.</summary>
public partial class TeachWindow : Window
{
    private readonly VoiceCommand _command;
    private readonly VoiceControl _voice;
    private readonly Recorder _recorder;
    private SpeechListener _listener = null!;
    private readonly DispatcherTimer _tick;
    private readonly Ellipse[] _dots;
    private float[][][]? _learned;
    private const string NoSound = "Can't hear anything";

    // These belong to the listening thread; a new round swaps them in one go.
    private sealed class Round { public readonly PhraseTeacher Teacher = new(); public CommandSpotter? Trial; }
    private volatile Round _round = new();
    private volatile float _level;

    public TeachWindow(VoiceCommand command, Recorder recorder, VoiceControl voice)
    {
        (_command, _recorder, _voice) = (command, recorder, voice);
        InitializeComponent();
        Theme.Dress(this);
        CommandName.Text = Phrases.Label(command);
        PhraseName.Text = voice.Taught.TryGetValue(command, out var known) ? known.Name : Phrases.Example(command);
        RemoveButton.Visibility = known is null ? Visibility.Collapsed : Visibility.Visible;
        _dots = [.. Enumerable.Range(0, PhraseTeacher.Needed).Select(_ => new Ellipse { Width = 14, Height = 14, Margin = new Thickness(0, 0, 8, 0), StrokeThickness = 2, Stroke = (Brush)FindResource("Phosphor") })];
        foreach (var dot in _dots) Dots.Children.Add(dot);
        voice.Pause(true); // a phrase being taught must not be carried out
        var microphones = MainWindow.Microphones(recorder.Settings);
        MicrophoneBox.ItemsSource = microphones;
        MicrophoneBox.SelectedItem = microphones.Find(m => m.Value as string == recorder.Settings.MicrophoneId); // starts listening
        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Background, (_, _) =>
        {
            Level.Value = Math.Clamp(1 + Math.Log10(Math.Max(_level, 1e-5)) / 3, 0, 1); // from -60 dB up
            if (_listener.Problem is { } problem) (Prompt.Text, Hint.Text) = (NoSound, problem);
            else if (Prompt.Text == NoSound) AskAgain();
        }, Dispatcher);
        Loaded += (_, _) => { PhraseName.Focus(); PhraseName.SelectAll(); };
    }

    private void MicrophoneChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        string? id = (MicrophoneBox.SelectedItem as MainWindow.Choice)?.Value as string;
        if (id != _recorder.Settings.MicrophoneId) _ = _recorder.ApplyAsync(_recorder.Settings with { MicrophoneId = id });
        if (_listener is { } old) Task.Run(old.Dispose);
        StartOver(); // a phrase sounds different through another microphone
        var match = _recorder.Settings.VoiceMatch;
        SpeechListener? mine = null;
        _listener = mine = new SpeechListener(id, (chunk, vector) => { if (mine is null || mine == _listener) Hear(chunk, vector, match); });
    }

    private void Hear(ReadOnlySpan<short> chunk, float[] vector, Match match)
    {
        var round = _round;
        if (round.Trial is { } trial)
        {
            _level = Loudness(chunk);
            if (trial.Next(vector) is not null) Dispatcher.BeginInvoke(() => { if (round == _round) (Prompt.Text, Hint.Text) = ("Heard you", "It works. Save it, or try again."); });
            return;
        }
        var answer = round.Teacher.Next(chunk, vector);
        _level = round.Teacher.Level;
        if (answer == PhraseTeacher.Answer.None) return;
        var (count, result) = (round.Teacher.Count, round.Teacher.Result);
        if (result is not null) round.Trial = new CommandSpotter(new Dictionary<VoiceCommand, float[][][]> { [_command] = result }, match);
        Dispatcher.BeginInvoke(() => { if (round == _round) Show(answer, count, result); });
    }

    private static float Loudness(ReadOnlySpan<short> chunk)
    {
        double sum = 0;
        foreach (short s in chunk) sum += (double)s * s;
        return (float)(Math.Sqrt(sum / chunk.Length) / 32768);
    }

    private void Show(PhraseTeacher.Answer answer, int count, float[][][]? result)
    {
        for (int i = 0; i < _dots.Length; i++) _dots[i].Fill = i < count ? (Brush)FindResource("Phosphor") : null;
        System.Windows.Automation.AutomationProperties.SetName(Dots, $"Heard {count} of {_dots.Length} times");
        AgainButton.Visibility = Visibility.Visible;
        if (result is not null)
        {
            (_learned, SaveButton.IsEnabled) = (result, PhraseName.Text.Trim() != "");
            (Prompt.Text, Hint.Text) = ("Learned", "Say it once more to try it, or save it now.");
            var close = _voice.Taught.Where(p => p.Key != _command && PhraseMatcher.Confusable(p.Value.Takes, result)).Select(p => $"“{p.Value.Name}”").ToList();
            Warning.Text = $"This sounds much like {string.Join(" and ", close)}, so Jarvis may mix them up.";
            Warning.Visibility = close.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        (Prompt.Text, Hint.Text) = answer switch
        {
            PhraseTeacher.Answer.Good => (count == 1 ? "Got it. Say it again" : "Once more", "Say it the way you would while playing."),
            PhraseTeacher.Answer.Different => ("Say it again", "That sounded different from before."),
            PhraseTeacher.Answer.TooShort => ("A bit longer, please", "Use two or three words. Short sounds come up in ordinary talk too often."),
            PhraseTeacher.Answer.TooQuiet => ("Say it louder", "That was too quiet. Move closer to the microphone, or raise its level in Windows."),
            _ => ("Say only the phrase", "That went on too long. If music or a game is playing, turn it down for now."),
        };
    }

    private void AskAgain()
    {
        (Prompt.Text, Hint.Text) = _learned is null ? ("Say it now", "Three times in all, with a short pause after each.") : ("Learned", "Say it once more to try it, or save it now.");
    }

    private void AgainClick(object sender, RoutedEventArgs e) => StartOver();

    private void StartOver()
    {
        (_round, _learned) = (new Round(), null);
        foreach (var dot in _dots) dot.Fill = null;
        SaveButton.IsEnabled = false;
        Warning.Visibility = AgainButton.Visibility = Visibility.Collapsed;
        AskAgain();
    }

    private void NameChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        // An existing phrase may be given another name without teaching it again.
        bool renamed = _learned is null && _voice.Taught.TryGetValue(_command, out var known) && known.Name != PhraseName.Text.Trim();
        SaveButton.IsEnabled = PhraseName.Text.Trim() != "" && (_learned is not null || renamed);
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        string name = PhraseName.Text.Trim();
        if (_learned is { } takes) Keep(new Phrase(name, takes));
        else if (_voice.Taught.TryGetValue(_command, out var known)) Keep(known with { Name = name });
    }

    private void RemoveClick(object sender, RoutedEventArgs e) => Keep(null);

    private void Keep(Phrase? phrase)
    {
        try { _voice.Teach(_command, phrase); Close(); }
        catch (Exception x)
        {
            Log.Write($"Voice phrases: {x}");
            Warning.Text = "The phrase could not be saved. Details are in the log.";
            Warning.Visibility = Visibility.Visible;
        }
    }

    private void WindowClosed(object? sender, EventArgs e)
    {
        _tick.Stop();
        Task.Run(_listener.Dispose);
        _voice.Pause(false);
    }
}
