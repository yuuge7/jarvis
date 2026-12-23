using System.Windows;
using System.Windows.Threading;
using Jarvis.Engine;

namespace Jarvis;

/// <summary>Plays a clip and keeps the part between two marks, without re-encoding.</summary>
public partial class TrimWindow : Window
{
    private readonly string _path;
    private readonly DispatcherTimer _follow;
    private bool _playing, _following, _busy;

    public TrimWindow(string path)
    {
        _path = path;
        InitializeComponent();
        Theme.Dress(this);
        Title = "Trim " + Path.GetFileNameWithoutExtension(path);
        // The length comes from the file, so marks work even if this PC cannot preview the codec.
        double seconds = ClipLibrary.ReadLength(path)?.TotalSeconds ?? 0;
        Position.Maximum = Position.SelectionEnd = seconds;
        _follow = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) => Follow(), Dispatcher) { IsEnabled = false };
        Player.Source = new Uri(path);
        Player.Play();
        Player.Pause(); // loads it and shows the first frame
        ShowTimes("Move to where the clip should begin, then choose Start here.");
    }

    private void ShowTimes(string? note = null)
    {
        double length = Position.SelectionEnd - Position.SelectionStart;
        Times.Text = $"{Format(Position.Value)}   keeps {Format(length)}";
        SaveButton.IsEnabled = ReplaceButton.IsEnabled = !_busy && length >= 0.5 && length < Position.Maximum - 0.05;
        if (note is not null) Note.Text = note;
        static string Format(double s) => TimeSpan.FromSeconds(Math.Max(0, s)).ToString(@"m\:ss\.f");
    }

    private void Opened(object sender, RoutedEventArgs e) => ShowTimes();

    private void Failed(object sender, ExceptionRoutedEventArgs e)
    {
        Log.Write($"Preview: {e.ErrorException?.Message}");
        PlayButton.IsEnabled = false;
        ShowTimes("This PC can't preview the clip. HEVC needs the HEVC Video Extensions from the Microsoft Store. Trimming still works.");
    }

    private void Ended(object sender, RoutedEventArgs e) => Pause();

    private void PlayClick(object sender, RoutedEventArgs e)
    {
        if (_playing) { Pause(); return; }
        if (Position.Value >= Position.SelectionEnd - 0.05) Position.Value = Position.SelectionStart;
        Player.Play();
        (_playing, _follow.IsEnabled, PlayButton.Content) = (true, true, "Pause");
    }

    private void Pause()
    {
        Player.Pause();
        (_playing, _follow.IsEnabled, PlayButton.Content) = (false, false, "Play");
    }

    private void Follow()
    {
        double now = Player.Position.TotalSeconds;
        bool atEnd = now >= Position.SelectionEnd && Position.Value < Position.SelectionEnd; // stop at the mark, as the saved clip will
        _following = true;
        Position.Value = now;
        _following = false;
        if (atEnd) Pause();
    }

    private void PositionChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_following && Player is not null) Player.Position = TimeSpan.FromSeconds(e.NewValue);
        if (Times is not null) ShowTimes();
    }

    private void StartClick(object sender, RoutedEventArgs e)
    {
        if (Position.Value >= Position.SelectionEnd) Position.SelectionEnd = Position.Maximum;
        Position.SelectionStart = Position.Value;
        ShowTimes("Now move to the end and choose End here. The saved clip may begin up to a second early, so quality stays untouched.");
    }

    private void EndClick(object sender, RoutedEventArgs e)
    {
        if (Position.Value <= Position.SelectionStart) Position.SelectionStart = 0;
        Position.SelectionEnd = Position.Value;
        ShowTimes("The saved clip may begin up to a second early, so quality stays untouched.");
    }

    private async void SaveClick(object sender, RoutedEventArgs e)
    {
        string stem = Path.Combine(Path.GetDirectoryName(_path)!, Path.GetFileNameWithoutExtension(_path) + " trimmed"), target = stem + ".mp4";
        for (int i = 2; File.Exists(target); i++) target = $"{stem} ({i}).mp4";
        await Work(from => ClipTrimmer.Trim(_path, target, from.Start, from.End), "A new, shorter clip was saved.");
    }

    private async void ReplaceClick(object sender, RoutedEventArgs e)
    {
        Pause();
        Player.Close(); // lets go of the file
        Player.Source = null;
        nint window = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (await Work(range => ClipTrimmer.TrimOriginal(_path, range.Start, range.End, window), "")) Close();
        else { Player.Source = new Uri(_path); Player.Pause(); }
    }

    private async Task<bool> Work(Action<(TimeSpan Start, TimeSpan End)> work, string done)
    {
        var range = (TimeSpan.FromSeconds(Position.SelectionStart), TimeSpan.FromSeconds(Position.SelectionEnd));
        _busy = true;
        using var unfinished = Unfinished.Begin();
        ShowTimes("Saving");
        try { await Task.Run(() => work(range)); _busy = false; ShowTimes(done); return true; }
        catch (OperationCanceledException) { _busy = false; ShowTimes("The clip stays as it was."); return false; }
        catch (Exception e)
        {
            Log.Write($"Trim: {e}");
            _busy = false;
            ShowTimes("The clip could not be trimmed: " + e.Message);
            return false;
        }
    }

    private void WindowClosed(object? sender, EventArgs e) { _follow.Stop(); Player.Close(); }
}
