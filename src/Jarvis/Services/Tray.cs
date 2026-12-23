using System.Drawing;
using System.Windows.Forms;

namespace Jarvis;

/// <summary>The notification-area icon and its menu.</summary>
public sealed class Tray : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly Recorder _recorder;
    private readonly Updates _updates;
    private readonly ToolStripMenuItem _save, _record, _screenshot, _replay, _microphone, _voice, _webcam, _update;
    private readonly Icon _normal, _off, _recording;
    private bool _explained;

    public Tray(Recorder recorder, Updates updates, Action open, Action quit)
    {
        (_recorder, _updates) = (recorder, updates);
        using (var s = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Jarvis;component/Assets/Jarvis.ico")).Stream) _normal = new Icon(s, SystemInformation.SmallIconSize);
        _off = Variant(_normal, dim: true);
        _recording = Variant(_normal, dim: false);

        _save = new ToolStripMenuItem("Save clip", null, (_, _) => _ = recorder.SaveClipAsync());
        _record = new ToolStripMenuItem("Start recording", null, (_, _) => _ = recorder.ToggleRecordingAsync());
        _screenshot = new ToolStripMenuItem("Take screenshot", null, (_, _) => _ = recorder.ScreenshotAsync());
        _replay = new ToolStripMenuItem("Instant replay", null, (_, _) => _ = recorder.ApplyAsync(recorder.Settings with { ReplayOn = !recorder.Settings.ReplayOn }));
        _microphone = new ToolStripMenuItem("Microphone", null, (_, _) => _ = recorder.ApplyAsync(recorder.Settings with { Microphone = !recorder.Settings.Microphone }));
        _voice = new ToolStripMenuItem("Voice commands", null, (_, _) => _ = recorder.ApplyAsync(recorder.Settings with { Voice = !recorder.Settings.Voice }));
        _webcam = new ToolStripMenuItem("Webcam", null, (_, _) => _ = recorder.ApplyAsync(recorder.Settings with { Webcam = !recorder.Settings.Webcam }));
        _update = new ToolStripMenuItem("", null, (_, _) => { open(); _ = updates.InstallAsync(); });
        var menu = new ContextMenuStrip();
        var openItem = new ToolStripMenuItem("Open Jarvis", null, (_, _) => open());
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        menu.Items.AddRange([openItem, _update, new ToolStripSeparator(), _save, _record, _screenshot, new ToolStripSeparator(), _replay, _microphone, _voice, _webcam, new ToolStripSeparator(),
            new ToolStripMenuItem("Open clips folder", null, (_, _) => ClipLibrary.OpenFolder(recorder.Settings.Folder)),
            new ToolStripMenuItem("Quit", null, (_, _) => quit())]);
        _icon = new NotifyIcon { ContextMenuStrip = menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) open(); };
        _icon.BalloonTipClicked += (_, _) => open();
        recorder.Changed += Refresh;
        updates.Changed += Refresh;
        Refresh();
    }

    private void Refresh()
    {
        var s = _recorder.Settings;
        _icon.Icon = _recorder.IsRecording ? _recording : s.ReplayOn && !_recorder.IsWaiting ? _normal : _off;
        _icon.Text = _recorder.IsRecording ? "Jarvis: recording" : _recorder.IsWaiting ? "Jarvis: waiting for a fullscreen game" : s.ReplayOn ? $"Jarvis: {Hotkeys.Pretty(s.SaveHotkey)} saves the last {MainWindow.Duration(s.ReplaySeconds)}" : "Jarvis: instant replay is off";
        _save.Text = $"Save the last {MainWindow.Duration(s.ReplaySeconds)}";
        _save.ShortcutKeyDisplayString = Keys(s.SaveHotkey);
        _save.Enabled = s.ReplayOn;
        _record.Text = _recorder.IsRecording ? "Stop recording" : "Start recording";
        _record.ShortcutKeyDisplayString = Keys(s.RecordHotkey);
        _screenshot.ShortcutKeyDisplayString = Keys(s.ScreenshotHotkey);
        _replay.ShortcutKeyDisplayString = Keys(s.ReplayHotkey);
        _microphone.ShortcutKeyDisplayString = Keys(s.MicrophoneHotkey);
        _microphone.Checked = s.Microphone;
        _voice.Checked = s.Voice;
        _webcam.ShortcutKeyDisplayString = Keys(s.WebcamHotkey);
        _webcam.Checked = s.Webcam;
        _replay.Checked = s.ReplayOn;
        _update.Visible = _updates.Newer is not null;
        _update.Text = $"Update to {_updates.Newer?.Name}";
        _update.Enabled = _updates.Progress is null;

        static string Keys(string? k) => string.IsNullOrEmpty(k) ? "" : Hotkeys.Pretty(k);
    }

    /// <summary>Said once per run, the first time the window is closed.</summary>
    public void ExplainOnce()
    {
        if (_explained) return;
        _explained = true;
        _icon.ShowBalloonTip(4000, "Jarvis is still running", "It stays here, next to the clock. Right-click the icon to quit.", ToolTipIcon.None);
    }

    private static Icon Variant(Icon source, bool dim)
    {
        using var b = source.ToBitmap();
        if (dim)
            for (int y = 0; y < b.Height; y++)
                for (int x = 0; x < b.Width; x++)
                {
                    var c = b.GetPixel(x, y);
                    int grey = (c.R + c.G + c.B) / 3;
                    b.SetPixel(x, y, Color.FromArgb(c.A * 7 / 10, grey, grey, grey));
                }
        else
        {
            using var g = Graphics.FromImage(b);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float d = b.Width * 0.6f;
            g.FillEllipse(Brushes.White, b.Width - d, b.Height - d, d, d);
            using var red = new SolidBrush(Color.FromArgb(214, 48, 32));
            g.FillEllipse(red, b.Width - d + 1, b.Height - d + 1, d - 2, d - 2);
        }
        return Icon.FromHandle(b.GetHicon()); // two of these per run, freed with the process
    }

    public void Dispose() { _recorder.Changed -= Refresh; _updates.Changed -= Refresh; _icon.Visible = false; _icon.Dispose(); }
}
