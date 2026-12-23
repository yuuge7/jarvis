using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Jarvis.Engine;
using NAudio.CoreAudioApi;

namespace Jarvis;

public partial class MainWindow : Window
{
    internal sealed record Choice(string Text, object? Value) { public override string ToString() => Text; }

    public sealed class ClipItem(ClipFile file) : INotifyPropertyChanged
    {
        private ImageSource? _image;
        public ClipFile File { get; } = file;
        public Visibility TrimVisibility => File.IsPicture ? Visibility.Collapsed : Visibility.Visible;
        public Visibility LengthVisibility => File.LengthText == "" ? Visibility.Collapsed : Visibility.Visible;
        public string Spoken => $"{File.Title}, {File.When}, {File.LengthText}";
        public ImageSource? Image { get => _image; set { _image = value; PropertyChanged?.Invoke(this, new(nameof(Image))); } }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private readonly Recorder _recorder;
    private readonly Hotkeys _hotkeys;
    private readonly VoiceControl _voice;
    private readonly Updates _updates;
    private readonly Dictionary<VoiceCommand, Button> _phrases = [];
    private readonly DispatcherTimer _live;
    private readonly float[] _peaks = new float[TapeStrip.Bars];
    private bool _loading = true; // controls also report changes while the window is being built
    private Button? _picking;
    private readonly Dictionary<Shortcut, Button> _shortcuts = [];
    private readonly DispatcherTimer _settle; // sliders apply once they stop moving
    /// <summary>What the length slider steps through: fine steps for short clips, coarse for long ones.</summary>
    private static readonly int[] Lengths = [.. Steps(15, 120, 5), .. Steps(120, 300, 15), .. Steps(300, 1200, 60), 1200];
    private int _clipsVersion;

    public MainWindow(Recorder recorder, Hotkeys hotkeys, VoiceControl voice, Updates updates)
    {
        (_recorder, _hotkeys, _voice, _updates) = (recorder, hotkeys, voice, updates);
        InitializeComponent();
        Theme.Dress(this);
        _settle = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Normal, (_, _) => { _settle!.Stop(); ApplySettings(); }, Dispatcher) { IsEnabled = false };
        Length.Maximum = Lengths.Length - 1;
        foreach (var (which, label) in new[] { (Shortcut.Save, "Save clip"), (Shortcut.Short, "Save short clip"), (Shortcut.Record, "Record"), (Shortcut.Screenshot, "Screenshot"), (Shortcut.Replay, "Replay on or off"), (Shortcut.Microphone, "Microphone"), (Shortcut.Webcam, "Webcam"), (Shortcut.Open, "Open Jarvis") })
            AddShortcutRow(which, label);
        foreach (var which in Enum.GetValues<VoiceCommand>()) AddPhraseRow(which);
        VersionText.Text = "Jarvis " + typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
        ShowFilters([]);
        LoadChoices();
        ShowSettings();
        _live = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => ShowLive(), Dispatcher);
        IsVisibleChanged += (_, _) =>
        {
            _live.IsEnabled = IsVisible;
            if (IsVisible) { LoadChoices(); ShowSettings(); }
        };
        StateChanged += (_, _) => _live.IsEnabled = IsVisible && WindowState != WindowState.Minimized;
        Activated += (_, _) => LoadClips();
        recorder.Changed += ShowSettings;
        voice.Changed += ShowSettings;
        updates.Changed += ShowUpdate;
        ShowUpdate();
        recorder.FileSaved += ShowSaved;
        Closed += (_, _) => LetGo();
        ShowLive();
        LoadClips();
    }

    private void ShowSaved(string path) { Strip.Flash(); LoadClips(); }

    /// <summary>The rest of Jarvis outlives this window. Whatever still pointed here would keep it in memory.</summary>
    private void LetGo()
    {
        if (_settle.IsEnabled) ApplySettings(); // a slider was moved just now
        if (_picking is not null) EndPicking();
        _live.Stop();
        _clipsVersion++; // ends loading of thumbnails
        _recorder.Changed -= ShowSettings;
        _recorder.FileSaved -= ShowSaved;
        _voice.Changed -= ShowSettings;
        _updates.Changed -= ShowUpdate;
    }

    internal static string Duration(int seconds) => seconds < 60 ? $"{seconds} seconds" : seconds == 60 ? "minute" : seconds % 60 == 0 ? $"{seconds / 60} minutes" : $"{seconds / 60.0:0.#} minutes";

    private static IEnumerable<int> Steps(int from, int to, int by) { for (int n = from; n < to; n += by) yield return n; }

    private void AddShortcutRow(Shortcut which, string label)
    {
        var button = AddRow(HotkeyRows, label, " shortcut", which + "Hotkey");
        button.Tag = which;
        button.Click += HotkeyClick;
        button.LostKeyboardFocus += HotkeyLostFocus;
        button.PreviewKeyDown += HotkeyKeyDown;
        _shortcuts[which] = button;
    }

    private void AddPhraseRow(VoiceCommand which)
    {
        var button = AddRow(PhraseRows, Phrases.Label(which), " phrase", which + "Phrase");
        button.MaxWidth = 150;
        button.Click += (_, _) => { new TeachWindow(which, _recorder, _voice) { Owner = this }.ShowDialog(); ShowSettings(); };
        _phrases[which] = button;
    }

    private static Button AddRow(StackPanel rows, string label, string kind, string id)
    {
        var button = new Button { MinWidth = 126, Margin = new Thickness(0, 3, 0, 3) };
        System.Windows.Automation.AutomationProperties.SetName(button, label + kind);
        System.Windows.Automation.AutomationProperties.SetAutomationId(button, id);
        DockPanel.SetDock(button, Dock.Right);
        var row = new DockPanel { MinHeight = 38 };
        row.Children.Add(button);
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        rows.Children.Add(row);
        return button;
    }

    // ---- Settings ----

    private void LoadChoices()
    {
        _loading = true;
        var s = _recorder.Settings;
        Fill(QualityBox, Enum.GetValues<Quality>().Select(q => new Choice(q.ToString(), q)));
        Fill(Resolution, [new("Display", 0), new("1440p", 1440), new("1080p", 1080), new("720p", 720)]);
        Fill(FrameRate, [new("30 fps", 30), new("60 fps", 60), new("120 fps", 120)]);
        var shorts = new SortedSet<int> { 5, 10, 15, 20, 30, 45, 60, 120, s.ShortSeconds };
        Fill(ShortLength, shorts.Select(n => new Choice(n < 60 ? $"{n} s" : n % 60 == 0 ? $"{n / 60} min" : $"{n / 60} min {n % 60} s", n)));
        Fill(Codec, [new("H.264", false), new("HEVC", true)]);
        var limits = new SortedSet<int> { 10, 25, 50, 100, 250, 500, 1000 };
        if (s.DiskLimit > 0) limits.Add(s.DiskLimit);
        Fill(DiskLimit, limits.Select(g => new Choice($"{g} GB", g)).Prepend(new("No limit", 0)));
        Choice[] corners = [new("Top left", Corner.TopLeft), new("Top right", Corner.TopRight), new("Bottom left", Corner.BottomLeft), new("Bottom right", Corner.BottomRight)];
        Fill(IndicatorBox, corners.Prepend(new("Off", Corner.Off)));
        Fill(MessageCorner, corners);
        Fill(MessageSeconds, new SortedSet<int> { 2, 3, 5, 8, s.MessageSeconds }.Select(n => new Choice(n == 1 ? "1 second" : $"{n} seconds", n)));
        var recordings = new SortedSet<int> { 10, 30, 60, 120, 240 };
        if (s.RecordLimit > 0) recordings.Add(s.RecordLimit);
        Fill(RecordLimit, recordings.Select(n => new Choice(n < 60 || n % 60 != 0 ? $"{n} minutes" : n == 60 ? "1 hour" : $"{n / 60} hours", n)).Prepend(new("Never", 0)));
        Fill(PictureType, [new("PNG, exact", false), new("JPEG, smaller files", true)]);
        Fill(LookBox, [new("Same as Windows", Look.Windows), new("Light", Look.Light), new("Dark", Look.Dark)]);
        var displays = new List<Choice> { new("Main display", null) };
        try { displays.AddRange(Display.All().Select(d => new Choice(d.Label, d.DeviceName))); } catch (Exception e) { Log.Write($"Displays: {e.Message}"); }
        if (s.Display is not null && displays.All(d => d.Value as string != s.Display)) displays.Add(new("Unplugged display", s.Display));
        Fill(DisplayBox, displays);
        Fill(MicrophoneBox, Microphones(s));
        Fill(VoiceMatch, Enum.GetValues<Match>().Select(m => new Choice(m.ToString(), m)));
        var webcams = new List<Choice> { new("Automatic", null) };
        try { webcams.AddRange(Engine.Webcam.All().Select(d => new Choice(d.Name, d.Id))); } catch (Exception e) { Log.Write($"Webcams: {e.Message}"); }
        if (s.WebcamId is not null && webcams.All(w => w.Value as string != s.WebcamId)) webcams.Add(new("Unplugged webcam", s.WebcamId));
        Fill(WebcamBox, webcams);
        Fill(WebcamCorner, corners);
        Fill(WebcamSize, Settings.WebcamSizes.Zip(["Small", "Medium", "Large"], (size, name) => new Choice(name, size)));
        _loading = false;

        static void Fill(ComboBox box, IEnumerable<Choice> items) => box.ItemsSource = items.ToList();
    }

    internal static List<Choice> Microphones(Settings s)
    {
        var microphones = new List<Choice> { new("Windows default", null) };
        try
        {
            using var devices = new MMDeviceEnumerator();
            foreach (var d in devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)) using (d) microphones.Add(new(d.FriendlyName, d.ID));
        }
        catch (Exception e) { Log.Write($"Microphones: {e.Message}"); }
        if (s.MicrophoneId is not null && microphones.All(m => m.Value as string != s.MicrophoneId)) microphones.Add(new("Unplugged microphone", s.MicrophoneId));
        return microphones;
    }

    private void ShowSettings()
    {
        _loading = true;
        var s = _recorder.Settings;
        if (!_settle.IsEnabled)
        {
            Length.Value = Array.IndexOf(Lengths, Lengths.MinBy(n => Math.Abs(n - s.ReplaySeconds)));
            Bitrate.Value = s.CustomBitrate;
            SystemVolume.Value = s.SystemVolume;
            MicrophoneVolume.Value = s.MicrophoneVolume;
            SoundVolume.Value = s.SoundVolume;
        }
        ShowSliderText();
        Pick(Codec, s.Hevc); Pick(DiskLimit, s.DiskLimit); Pick(IndicatorBox, s.Indicator);
        Pick(ShortLength, s.ShortSeconds);
        OnlyInGames.IsChecked = s.OnlyInGames;
        FreshAfterSave.IsChecked = s.FreshAfterSave;
        Pointer.IsChecked = s.Pointer;
        GameFolders.IsChecked = s.GameFolders;
        CopyNew.IsChecked = s.CopyNew;
        CheckUpdates.IsChecked = s.CheckUpdates;
        Pick(RecordLimit, s.RecordLimit); Pick(PictureType, s.JpegScreenshots); Pick(LookBox, s.Look);
        Pick(MessageCorner, s.MessageCorner); Pick(MessageSeconds, s.MessageSeconds);
        SoundVolumeRow.Visibility = Shown(s.SaveSound);
        Pick(QualityBox, s.Quality); Pick(Resolution, s.MaxHeight);
        Pick(FrameRate, s.Fps); Pick(DisplayBox, s.Display); Pick(MicrophoneBox, s.MicrophoneId);
        ReplayOn.IsChecked = s.ReplayOn;
        SystemAudio.IsChecked = s.SystemAudio;
        Microphone.IsChecked = s.Microphone;
        PushToTalk.IsChecked = s.PushToTalk;
        Webcam.IsChecked = s.Webcam;
        WebcamMirror.IsChecked = s.WebcamMirror;
        Pick(WebcamBox, s.WebcamId); Pick(WebcamCorner, s.WebcamCorner); Pick(WebcamSize, s.WebcamSize);
        WebcamRows.Visibility = Shown(s.Webcam);
        SeparateTracks.IsChecked = s.SeparateTracks;
        ShowMessages.IsChecked = s.ShowMessages;
        BitrateRow.Visibility = Shown(s.Quality == Quality.Custom);
        SystemVolumeRow.Visibility = Shown(s.SystemAudio);
        MicrophoneRows.Visibility = Shown(s.Microphone);
        TalkRow.Visibility = Shown(s.PushToTalk);
        MicrophoneBox.Visibility = Shown(s.Microphone || s.Voice);
        Voice.IsChecked = s.Voice;
        VoiceRows.Visibility = Shown(s.Voice);
        Pick(VoiceMatch, s.VoiceMatch);
        foreach (var (which, button) in _phrases)
        {
            string? phrase = _voice.Taught.GetValueOrDefault(which)?.Name;
            button.Content = new TextBlock { Text = phrase ?? "Teach", TextTrimming = TextTrimming.CharacterEllipsis };
            button.ToolTip = phrase;
        }
        SaveSound.IsChecked = s.SaveSound;
        try { AutoStart.IsChecked = AutoStartEntry.Enabled; } catch { AutoStart.IsEnabled = false; }
        FolderText.Text = s.Folder;
        FolderText.ToolTip = s.Folder;
        if (_picking is null)
        {
            foreach (var (which, button) in _shortcuts) button.Content = Hotkeys.Pretty(Hotkeys.Get(s, which));
            TalkButton.Content = Hotkeys.Pretty(s.TalkKey);
        }

        SaveText.Text = $"Save the last {Duration(s.ReplaySeconds)}";
        SaveKeys.Text = Keys(s.SaveHotkey);
        SaveButton.IsEnabled = s.ReplayOn;
        RecordText.Text = _recorder.IsRecording ? "Stop recording" : "Start recording";
        RecordKeys.Text = Keys(s.RecordHotkey);
        ScreenshotKeys.Text = Keys(s.ScreenshotHotkey);
        HotkeyProblem.Text = _hotkeys.Problem;
        HotkeyProblem.Visibility = _hotkeys.Problem is null ? Visibility.Collapsed : Visibility.Visible;

        // Changing these restarts capture, which would cut a running recording short.
        CaptureSettings.IsEnabled = !_recorder.IsRecording;
        var (w, h) = _recorder.Engine is { } e ? (e.Width, e.Height) : s.VideoSize(1920, 1080);
        double bitrate = s.Bitrate(w, h), megabytes = (bitrate / 8 + (s.SystemAudio ? 192000 : 0) + (s.Microphone ? 192000 : 0)) * s.ReplaySeconds / 1e6;
        string size = megabytes < 1000 ? $"{megabytes:0} MB" : $"{megabytes / 1000:0.0} GB";
        MemoryNote.Text = _recorder.IsRecording ? "Stop recording to change these." : $"Up to {bitrate / 1e6:0} Mbit/s, held in {size} of memory. Changing clip length or video starts the replay over."
                + (s.Hevc && _recorder.Engine is { State: EngineState.Running, IsHevc: false } ? " This GPU has no HEVC encoder, so H.264 is used." : s.Hevc ? " HEVC looks better at the same size, but some apps and PCs can't play it." : "");
        _loading = false;

        static Visibility Shown(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;
        static string Keys(string? k) => string.IsNullOrEmpty(k) ? "" : Hotkeys.Pretty(k);

        static void Pick(ComboBox box, object? value) => box.SelectedItem = box.Items.Cast<Choice>().FirstOrDefault(c => Equals(c.Value, value));
    }

    private void SettingChanged(object sender, RoutedEventArgs e) { if (!_loading) ApplySettings(); }

    private void SliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        ShowSliderText();
        _settle.Stop();
        _settle.Start();
    }

    private void ShowSliderText()
    {
        int n = Lengths[(int)Length.Value];
        LengthText.Text = n < 60 ? $"{n} s" : n % 60 == 0 ? $"{n / 60} min" : $"{n / 60} min {n % 60} s";
        BitrateText.Text = $"{Bitrate.Value:0} Mbit/s";
        SystemVolumeText.Text = $"{SystemVolume.Value:0}%";
        MicrophoneVolumeText.Text = $"{MicrophoneVolume.Value:0}%";
        SoundVolumeText.Text = $"{SoundVolume.Value:0}%";
    }

    private void ApplySettings()
    {
        _settle.Stop();
        var s = _recorder.Settings;
        T Value<T>(ComboBox box, T old) => box.SelectedItem is Choice c ? (T)c.Value! : old;
        _ = _recorder.ApplyAsync(s with
        {
            ReplayOn = ReplayOn.IsChecked == true,
            ReplaySeconds = Lengths[(int)Length.Value],
            ShortSeconds = Value(ShortLength, s.ShortSeconds),
            OnlyInGames = OnlyInGames.IsChecked == true,
            FreshAfterSave = FreshAfterSave.IsChecked == true,
            Pointer = Pointer.IsChecked == true,
            GameFolders = GameFolders.IsChecked == true,
            CopyNew = CopyNew.IsChecked == true,
            RecordLimit = Value(RecordLimit, s.RecordLimit),
            JpegScreenshots = Value(PictureType, s.JpegScreenshots),
            MessageCorner = Value(MessageCorner, s.MessageCorner),
            MessageSeconds = Value(MessageSeconds, s.MessageSeconds),
            SoundVolume = (int)SoundVolume.Value,
            Look = Value(LookBox, s.Look),
            CheckUpdates = CheckUpdates.IsChecked == true,
            CustomBitrate = (int)Bitrate.Value,
            SystemVolume = (int)SystemVolume.Value,
            MicrophoneVolume = (int)MicrophoneVolume.Value,
            PushToTalk = PushToTalk.IsChecked == true,
            Voice = Voice.IsChecked == true,
            VoiceMatch = Value(VoiceMatch, s.VoiceMatch),
            SeparateTracks = SeparateTracks.IsChecked == true,
            Hevc = Value(Codec, s.Hevc),
            DiskLimit = Value(DiskLimit, s.DiskLimit),
            Indicator = Value(IndicatorBox, s.Indicator),
            ShowMessages = ShowMessages.IsChecked == true,
            Quality = Value(QualityBox, s.Quality),
            MaxHeight = Value(Resolution, s.MaxHeight),
            Fps = Value(FrameRate, s.Fps),
            Display = Value(DisplayBox, s.Display),
            SystemAudio = SystemAudio.IsChecked == true,
            Microphone = Microphone.IsChecked == true,
            MicrophoneId = Value(MicrophoneBox, s.MicrophoneId),
            Webcam = Webcam.IsChecked == true,
            WebcamId = Value(WebcamBox, s.WebcamId),
            WebcamCorner = Value(WebcamCorner, s.WebcamCorner),
            WebcamSize = Value(WebcamSize, s.WebcamSize),
            WebcamMirror = WebcamMirror.IsChecked == true,
            SaveSound = SaveSound.IsChecked == true,
        });
        if (_recorder.Settings is { SaveSound: true } now && now.SoundVolume != s.SoundVolume) Chime.Play(false, now.SoundVolume);
    }

    /// <summary>Shows where messages will appear now.</summary>
    private void MessageChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        ApplySettings();
        var s = _recorder.Settings;
        Toast.Show("Messages appear here", $"They stay for {(s.MessageSeconds == 1 ? "a second" : $"{s.MessageSeconds} seconds")}.", _recorder.MonitorHandle, false, s.MessageCorner, s.MessageSeconds);
    }

    // ---- Updates ----

    private void ShowUpdate()
    {
        UpdateNote.Text = _updates.Status;
        CheckNow.IsEnabled = _updates.Repository is not null && _updates.Progress is null;
        UpdateRow.Visibility = _updates.Newer is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateText.Text = _updates.Progress is { } done ? $"{_updates.Status} {done:P0}" : _updates.Status;
        UpdateButton.IsEnabled = _updates.Progress is null;
        UpdateButton.Visibility = _updates.CanInstall ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CheckNowClick(object sender, RoutedEventArgs e) => _ = _updates.CheckAsync();
    private void UpdateClick(object sender, RoutedEventArgs e) => _ = _updates.InstallAsync();
    private void WhatsNewClick(object sender, RoutedEventArgs e) { if (_updates.Newer is { } release) ClipLibrary.Open(release.Page); }

    private void AutoStartChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        try { AutoStartEntry.Enabled = AutoStart.IsChecked == true; }
        catch (Exception x) { Log.Write($"Startup entry: {x.Message}"); ShowSettings(); }
    }

    private void ChangeFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose where clips are saved", InitialDirectory = Directory.Exists(_recorder.Settings.Folder) ? _recorder.Settings.Folder : "" };
        if (dialog.ShowDialog(this) != true) return;
        _ = _recorder.ApplyAsync(_recorder.Settings with { Folder = dialog.FolderName });
        LoadClips();
    }

    // ---- Shortcut picker ----

    private void HotkeyClick(object sender, RoutedEventArgs e)
    {
        if (_picking is not null) return;
        _picking = (Button)sender;
        _picking.Content = _picking == TalkButton ? "Press a key" : "Press keys";
        _hotkeys.Suspend(); // otherwise the current shortcut would fire instead of being typed
        Keyboard.Focus(_picking);
    }

    private void HotkeyKeyDown(object sender, KeyEventArgs e)
    {
        if (_picking != sender) return;
        e.Handled = true;
        // Accent keys and input methods hide the real key behind a stand-in.
        var key = e.Key switch { Key.System => e.SystemKey, Key.DeadCharProcessed => e.DeadCharProcessedKey, Key.ImeProcessed => e.ImeProcessedKey, var k => k };
        if (key == Key.Escape) { EndPicking(); return; }
        var s = _recorder.Settings;
        if (_picking == TalkButton)
        {
            if (Hotkeys.VirtualKey(key.ToString()) == 0) _picking.Content = "Can't use that key"; else EndPicking(s with { TalkKey = key.ToString() });
            return;
        }
        var which = (Shortcut)_picking.Tag;
        if (key is Key.Back or Key.Delete && Keyboard.Modifiers == 0) { EndPicking(Hotkeys.With(s, which, "")); return; }
        if (Hotkeys.Format(Keyboard.Modifiers, key) is not { } text) return; // still holding modifiers, or not usable alone
        if (_shortcuts.Keys.Any(o => o != which && Hotkeys.Get(s, o) == text)) { _picking.Content = "Already used"; return; }
        EndPicking(Hotkeys.With(s, which, text));
    }

    private void HotkeyLostFocus(object sender, KeyboardFocusChangedEventArgs e) { if (_picking == sender) EndPicking(); }

    private void EndPicking(Settings? changed = null)
    {
        _picking = null;
        _hotkeys.Apply(changed ?? _recorder.Settings);
        if (changed is not null) _ = _recorder.ApplyAsync(changed);
        ShowSettings();
    }

    // ---- Live display ----

    private void ShowLive()
    {
        var s = _recorder.Settings;
        var engine = _recorder.Engine;
        string title, detail;
        double held = 0;
        if (engine is null)
        {
            Array.Clear(_peaks);
            (title, detail) = _recorder.IsWaiting ? ("Waiting for a fullscreen game", "Nothing is captured until one starts.") : s.ReplayOn ? ("Starting", "") : ("Instant replay is off", "Turn it on to keep the last moments ready to save.");
        }
        else
        {
            engine.ReadPeaks(_peaks);
            held = engine.Buffered.Length / (double)Clock.Second;
            title = engine.State switch
            {
                EngineState.Starting => "Starting",
                EngineState.Running when _recorder.IsRecording && !s.ReplayOn => "Recording",
                EngineState.Running => held >= s.ReplaySeconds - 1 ? $"Holding the last {Duration(s.ReplaySeconds)}" : $"Holding {held:0} of {s.ReplaySeconds} seconds",
                EngineState.Interrupted => "Capture is paused",
                _ => "Capture stopped, trying again",
            };
            detail = engine.Problem ?? $"{engine.Display.Label.Split(',')[0]}, {engine.Width} × {engine.Height} at {engine.Fps} fps"
                + (engine.IsHardware ? "" : ". No GPU encoder found, so the processor does the work and games may slow down.")
                + (engine.AudioProblem is { } a ? $". {a}" : "")
                + (engine.CameraProblem is { } c ? $". {c}." : "");
        }
        if (StatusTitle.Text != title) StatusTitle.Text = title;
        if (StatusDetail.Text != detail) StatusDetail.Text = detail;
        RecordingTime.Text = _recorder.IsRecording && engine is not null ? "● " + engine.RecordingLength.ToString(engine.RecordingLength.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss") : "";
        Strip.Show(_peaks, held / s.ReplaySeconds, s.ReplaySeconds);
        if (s.Webcam) ShowWebcam(engine);
        string note = _voice.Taught.Count == 0 ? "Teach a phrase to begin." : _voice.Problem is { } p ? p : _voice.Last is { } last ? $"Listening. Last heard at {last.When:t}: {Phrases.Label(last.Command).ToLowerInvariant()}." : "Listening.";
        if (VoiceNote.Text != note) VoiceNote.Text = note;
    }

    private void ShowWebcam(ReplayEngine? engine)
    {
        bool live = false;
        if (engine?.CameraPicture is { } picture)
            lock (picture.Gate)
                if (picture.Version > 0)
                {
                    if (WebcamPreview.Source is not WriteableBitmap b || b.PixelWidth != picture.Width || b.PixelHeight != picture.Height)
                        WebcamPreview.Source = b = new WriteableBitmap(picture.Width, picture.Height, 96, 96, PixelFormats.Bgr32, null);
                    b.WritePixels(new Int32Rect(0, 0, picture.Width, picture.Height), picture.Pixels, picture.Width * 4, 0);
                    live = true;
                }
        WebcamPreview.Visibility = live ? Visibility.Visible : Visibility.Hidden;
        WebcamNote.Text = live ? "" : engine is null ? "The camera is off, because nothing is being captured." : engine.CameraProblem ?? "Starting the camera";
    }

    private void SaveClick(object sender, RoutedEventArgs e) => _ = _recorder.SaveClipAsync();
    private void RecordClick(object sender, RoutedEventArgs e) => _ = _recorder.ToggleRecordingAsync();
    private void OpenFolderClick(object sender, RoutedEventArgs e) => ClipLibrary.OpenFolder(_recorder.Settings.Folder);

    private void ScreenshotClick(object sender, RoutedEventArgs e) => _ = _recorder.ScreenshotAsync();

    // ---- Clips ----

    private const int Page = 60;
    private int _showing = Page;

    private void FilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _showing = Page;
        LoadClips();
    }

    private void OlderClick(object sender, RoutedEventArgs e) { _showing += Page; LoadClips(); }

    /// <summary>Fills the filter with the games there are clips of, keeping the current choice.</summary>
    private void ShowFilters(List<string> games)
    {
        var wanted = new List<Choice> { new("Everything", null), new("Videos", false), new("Screenshots", true) };
        wanted.AddRange(games.Select(g => new Choice(g, g)));
        if (Filter.ItemsSource is List<Choice> now && now.SequenceEqual(wanted)) return;
        bool loading = _loading;
        _loading = true;
        var current = Filter.SelectedItem as Choice;
        Filter.ItemsSource = wanted;
        Filter.SelectedItem = wanted.Find(c => c == current) ?? wanted[0];
        _loading = loading;
    }

    private async void LoadClips()
    {
        int version = ++_clipsVersion;
        string folder = _recorder.Settings.Folder;
        var filter = Filter.SelectedItem as Choice;
        var (pictures, game, showing) = (filter?.Value as bool?, filter?.Value as string, _showing);
        ClipLibrary.Listing list;
        try { list = await Task.Run(() => ClipLibrary.List(folder, showing, pictures, game)); } catch (Exception e) { Log.Write($"Clips: {e.Message}"); return; }
        if (version != _clipsVersion) return;
        var files = list.Shown;
        ShowFilters(list.Games);
        if (Filter.SelectedItem as Choice != filter) { LoadClips(); return; } // the last clip of that game is gone
        OlderButton.Visibility = list.Matching > files.Count ? Visibility.Visible : Visibility.Collapsed;
        DiskUse.Text = $"{list.Size / 1e9:0.0} GB used";
        var old = (Clips.ItemsSource as List<ClipItem>)?.ToDictionary(i => i.File) ?? [];
        if (files.Count != old.Count || !files.All(old.ContainsKey))
        {
            var selected = Clips.SelectedItems.Cast<ClipItem>().Select(i => i.File.Path).ToHashSet();
            var items = files.Select(f => old.GetValueOrDefault(f) ?? new ClipItem(f)).ToList();
            Clips.ItemsSource = items;
            foreach (var item in items.Where(i => selected.Contains(i.File.Path))) Clips.SelectedItems.Add(item);
        }
        NoClips.Text = pictures == true ? "No screenshots yet." : pictures == false ? "No videos yet."
            : string.IsNullOrEmpty(_recorder.Settings.SaveHotkey) ? "No clips yet. Saved clips, recordings and screenshots land here."
            : $"No clips yet. When something worth keeping happens, press {Hotkeys.Pretty(_recorder.Settings.SaveHotkey)} and it lands here.";
        NoClips.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in ((List<ClipItem>?)Clips.ItemsSource ?? []).Where(i => i.Image is null).ToList())
        {
            var image = await Task.Run(() => ClipLibrary.Thumbnail(item.File.Path));
            if (version != _clipsVersion) return;
            item.Image = image;
        }
    }

    // The tile buttons are handled here because WPF cannot attach click handlers inside an item container's template.
    private void ClipToolClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Button { Tag: string action } button) return;
        if (action == "Copy") CopyClick(button, e); else if (action == "Trim") TrimClick(button, e); else if (action == "More") ShowMenu(button); else PlayClick(button, e);
    }

    private void ClipMenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = Clips.SelectedItem is null;
        PrepareMenu();
    }

    private void PrepareMenu()
    {
        RenameItem.IsEnabled = Clips.SelectedItems.Count == 1;
        TrimItem.IsEnabled = ShrinkItem.IsEnabled = RenameItem.IsEnabled && Clips.SelectedItem is ClipItem { File.IsPicture: false };
    }

    private void ShowMenu(Button button)
    {
        if (Target(button) is not { } clip || Clips.ContextMenu is not { } menu) return;
        if (!Clips.SelectedItems.Contains(clip)) Clips.SelectedItem = clip;
        PrepareMenu();
        menu.PlacementTarget = button;
        menu.IsOpen = true;
    }

    private void ShrinkClick(object sender, RoutedEventArgs e)
    {
        if (Target(sender) is not { File.IsPicture: false } c) return;
        new ShrinkWindow(c.File.Path) { Owner = this }.ShowDialog();
        LoadClips();
    }

    private void RenameClick(object sender, RoutedEventArgs e)
    {
        if (Target(sender) is not { } c) return;
        if (new RenameWindow(c.File.Path) { Owner = this }.ShowDialog() == true) LoadClips();
    }

    /// <summary>What a command applies to: the tile whose button was clicked, otherwise the whole selection.</summary>
    private List<ClipItem> Targets(object sender) => sender is Button { DataContext: ClipItem one } ? [one] : Clips.SelectedItems.Cast<ClipItem>().ToList();

    private void TrimClick(object sender, RoutedEventArgs e)
    {
        if (Target(sender) is not { File.IsPicture: false } c) return;
        new TrimWindow(c.File.Path) { Owner = this }.ShowDialog();
        LoadClips();
    }

    private ClipItem? Target(object sender) => (sender as Button)?.DataContext as ClipItem ?? Clips.SelectedItem as ClipItem;

    private void PlayClick(object sender, RoutedEventArgs e) { if (Target(sender) is { } c) ClipLibrary.Play(c.File.Path); }
    private void RevealClick(object sender, RoutedEventArgs e) { if (Target(sender) is { } c) ClipLibrary.Reveal(c.File.Path); }
    private void DeleteClick(object sender, RoutedEventArgs e)
    {
        ClipLibrary.Recycle(new System.Windows.Interop.WindowInteropHelper(this).Handle, [.. Targets(sender).Select(c => c.File.Path)]);
        LoadClips();
    }

    private void CopyClick(object sender, RoutedEventArgs e)
    {
        if (Targets(sender) is not { Count: > 0 } c || !ClipLibrary.Copy(c.Select(i => i.File.Path).ToArray()) || sender is not Button b) return;
        b.Content = "Copied";
        var reset = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        reset.Tick += (_, _) => { reset.Stop(); b.Content = "Copy"; };
        reset.Start();
    }

    private void ClipDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || (e.OriginalSource as FrameworkElement)?.DataContext is not ClipItem c) return;
        for (var at = e.OriginalSource as DependencyObject; at is Visual and not ListBoxItem; at = VisualTreeHelper.GetParent(at))
            if (at is Button) return; // two quick clicks on Copy are not a request to open
        ClipLibrary.Play(c.File.Path);
    }

    private void ClipKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) PlayClick(this, e);
        else if (e.Key == Key.Delete) DeleteClick(this, e);
        else if (e.Key == Key.F2 && Clips.SelectedItems.Count == 1) RenameClick(this, e);
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) CopyClick(this, e);
        else return;
        e.Handled = true;
    }
}
