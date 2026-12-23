using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Jarvis;

/// <summary>
/// An optional small badge in a corner of the recorded display: replay on, recording time, microphone, webcam.
/// Like the messages it ignores the mouse and is hidden from recordings.
/// </summary>
public sealed class Indicator : Window
{
    private readonly Recorder _recorder;
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(9, 5, 9, 6) };
    private readonly TextBlock _time;
    private readonly DispatcherTimer _tick;
    private nint _handle;
    private (Corner, nint, bool, bool, bool, bool) _shown;

    public Indicator(Recorder recorder)
    {
        _recorder = recorder;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = (Brush)Application.Current.FindResource("Glass");
        Content = _row;
        AutomationProperties.SetName(this, "Jarvis status");
        _time = Text("", "#FF9C8A");
        _tick = new DispatcherTimer(TimeSpan.FromSeconds(0.5), DispatcherPriority.Background, (_, _) => ShowTime(), Dispatcher) { IsEnabled = false };
        recorder.Changed += Refresh;
        Closed += (_, _) => { recorder.Changed -= Refresh; _tick.Stop(); };
        Refresh();
    }

    private static TextBlock Text(string text, string colour) => new()
    {
        Text = text, FontFamily = (FontFamily)Application.Current.FindResource("Din"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
        Foreground = (Brush)new BrushConverter().ConvertFrom(colour)!,
    };

    private static Ellipse Dot(string colour) => new() { Width = 8, Height = 8, Margin = new Thickness(0, 1, 6, 0), VerticalAlignment = VerticalAlignment.Center, Fill = (Brush)new BrushConverter().ConvertFrom(colour)! };

    private void Refresh()
    {
        var s = _recorder.Settings;
        bool recording = _recorder.IsRecording, replay = s.ReplayOn && !_recorder.IsWaiting, live = recording || replay;
        var now = (s.Indicator, _recorder.MonitorHandle, recording, replay, s.Microphone, s.Webcam);
        if (now == _shown) return;
        _shown = now;
        _tick.IsEnabled = recording && s.Indicator != Corner.Off;
        if (s.Indicator == Corner.Off || !live) { Hide(); return; }

        _row.Children.Clear();
        _row.Children.Add(Dot(recording ? "#FF6B55" : "#8FE0C0"));
        if (recording) { ShowTime(); _row.Children.Add(_time); } else _row.Children.Add(Text("Replay", "#8FE0C0"));
        foreach (var (on, name) in new[] { (s.Microphone, "Mic"), (s.Webcam, "Cam") })
            if (on) { var label = Text(name, "#D5E4DD"); label.Margin = new Thickness(10, 0, 0, 0); _row.Children.Add(label); }
        try
        {
            if (_handle == 0) _handle = Toast.MakeGhost(this);
            Toast.MoveToCorner(this, _handle, _recorder.MonitorHandle, s.Indicator, 2);
        }
        catch (Exception e) { Log.Write($"Indicator: {e.Message}"); }
    }

    private void ShowTime()
    {
        var t = _recorder.Engine?.RecordingLength ?? default;
        _time.Text = t.ToString(t.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");
    }
}
