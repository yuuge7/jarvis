using System.Windows;
using System.Windows.Controls;
using Jarvis.Engine;

namespace Jarvis;

/// <summary>Makes a copy of a clip that fits a chat's size limit and puts it on the clipboard.</summary>
public partial class ShrinkWindow : Window
{
    private readonly string _path;
    private readonly CancellationTokenSource _cancel = new();
    private readonly ClipShrinker.Source? _source;
    private bool _busy;

    public ShrinkWindow(string path)
    {
        _path = path;
        InitializeComponent();
        Theme.Dress(this);
        ClipName.Text = Path.GetFileNameWithoutExtension(path);
        try { _source = ClipShrinker.Inspect(path); } catch (Exception e) { Log.Write($"Shrink: {e.Message}"); }
        Limit.ItemsSource = new[] { "10 MB", "25 MB", "50 MB" };
        Limit.SelectedIndex = 0;
    }

    private long Megabytes => int.Parse(((string)Limit.SelectedItem).Split(' ')[0]);

    private void LimitChanged(object sender, SelectionChangedEventArgs e)
    {
        MakeButton.IsEnabled = false;
        if (_source is not { } source) { Note.Text = "This clip can't be read."; return; }
        if (new FileInfo(_path) is { Exists: true } file && file.Length <= Megabytes * 1_000_000) { Note.Text = "The clip already fits. Use Copy instead."; return; }
        if (ClipShrinker.Fit(source, Megabytes * 1_000_000) is not { } plan) { Note.Text = "Too long for this size. Trim the clip first, or pick a larger size."; return; }
        Note.Text = $"The copy will be up to {Math.Min(plan.Width, plan.Height)}p at {plan.Fps} fps. The original stays as it is.";
        MakeButton.IsEnabled = true;
    }

    private async void MakeClick(object sender, RoutedEventArgs e)
    {
        long megabytes = Megabytes;
        string stem = Path.Combine(Path.GetDirectoryName(_path)!, $"{Path.GetFileNameWithoutExtension(_path)} {megabytes} MB"), target = stem + ".mp4";
        for (int i = 2; File.Exists(target); i++) target = $"{stem} ({i}).mp4";
        _busy = true;
        using var unfinished = Unfinished.Begin();
        MakeButton.IsEnabled = Limit.IsEnabled = false;
        Progress.Visibility = Visibility.Visible;
        Note.Text = "Making the copy";
        var progress = new Progress<double>(p => Progress.Value = p);
        try
        {
            await Task.Run(() => ClipShrinker.Shrink(_path, target, megabytes * 1_000_000, progress, _cancel.Token));
            double size = new FileInfo(target).Length / 1e6;
            Note.Text = ClipLibrary.Copy(target) ? $"Done, {size:0.0} MB. It's on the clipboard, so you can paste it into a chat." : $"Done, {size:0.0} MB. It's next to the original.";
            Progress.Value = 1;
            CloseButton.Content = "Close";
            CloseButton.Focus();
        }
        catch (OperationCanceledException) { }
        catch (Exception x)
        {
            Log.Write($"Shrink: {x}");
            Note.Text = x is InvalidOperationException or IOException ? x.Message : "The copy could not be made. Details are in the log.";
            Progress.Visibility = Visibility.Hidden;
            Limit.IsEnabled = MakeButton.IsEnabled = true;
        }
        _busy = false;
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    private void WindowClosed(object? sender, EventArgs e) { if (_busy) _cancel.Cancel(); }
}
