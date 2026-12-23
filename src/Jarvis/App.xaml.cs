using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Jarvis;

public partial class App : Application
{
    private readonly EventWaitHandle _show, _quit;
    private readonly bool _startHidden;
    private Recorder _recorder = null!;
    private Hotkeys _hotkeys = null!;
    private VoiceControl _voice = null!;
    private Tray _tray = null!;
    private Indicator _indicator = null!;
    private Updates _updates = null!;
    private DispatcherTimer _errands = null!;
    private MainWindow? _window;
    private (Rect Bounds, WindowState State, int Page)? _place; // where the window was, for when it opens again
    private bool _quitting;
    private string? _lastError;

    /// <summary>Set if Jarvis closes only to come back, on the other GPU or as a newer version.</summary>
    public string? StartAgain { get; private set; }
    /// <summary>The downloaded update has to take the place of this program first.</summary>
    public bool Update { get; private set; }
    /// <summary>How the update went that this start is the end of, or null if there was none.</summary>
    public bool? Updated { get; init; }

    public App(EventWaitHandle show, EventWaitHandle quit, bool startHidden)
    {
        (_show, _quit, _startHidden) = (show, quit, startHidden);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        InitializeComponent();
        DispatcherUnhandledException += (_, e) =>
        {
            string text = e.Exception.ToString();
            if (text != _lastError) Log.Write($"Unexpected error: {_lastError = text}");
            e.Handled = true; // a drawing glitch must not end a recording
        };
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var loaded = Settings.Load();
        Theme.Apply(loaded.Look);
        _hotkeys = new Hotkeys();
        var settings = _hotkeys.FillIn(loaded);
        if (settings != loaded) settings.Save();
        _recorder = new Recorder(settings, Dispatcher);
        _hotkeys.Pressed += which => { if (which == Shortcut.Open) ToggleWindow(); else _recorder.Do(which); };
        _updates = new Updates();
        _tray = new Tray(_recorder, _updates, ShowWindow, Quit);
        _indicator = new Indicator(_recorder);
        _voice = new VoiceControl(_recorder, Dispatcher);
        AutoStartEntry.Refresh();

        ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => Dispatcher.BeginInvoke(ShowWindow), null, -1, false);
        ThreadPool.RegisterWaitForSingleObject(_quit, (_, _) => Dispatcher.BeginInvoke(Quit), null, -1, false);
        SystemEvents.PowerModeChanged += (_, p) => { if (p.Mode == PowerModes.Suspend) Dispatcher.Invoke(() => _recorder.StopRecordingAsync("The PC went to sleep.")); };
        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(_recorder.DisplaysChanged);

        _recorder.WrongGpu += () =>
        {
            Log.Write("The recorded display belongs to the other GPU, starting again on that one.");
            StartAgain = _window is { IsVisible: true } ? "" : "--tray";
            Quit();
        };
        _recorder.Changed += () => Theme.Apply(_recorder.Settings.Look);
        _updates.Ready += FinishUpdate;
        _errands = new DispatcherTimer(TimeSpan.FromMinutes(5), DispatcherPriority.Background, (_, _) => LookForUpdate(), Dispatcher);
        LookForUpdate();
        if (Environment.ProcessPath is { } program) _ = Task.Run(() => Updates.CleanUpAsync(program));
        if (Updated is { } worked)
            _recorder.Notify(worked ? "Jarvis is updated" : "The update was not installed", worked ? "It's running again with your settings." : "The version you had is still here. Details are in the log.", !worked);
        _recorder.Start();
        if (!_startHidden) ShowWindow();
        else if (_hotkeys.Problem is { } problem) Toast.Show("Shortcut not available", problem, _recorder.MonitorHandle, true, settings.MessageCorner, settings.MessageSeconds);
    }

    private async void LookForUpdate()
    {
        if (_recorder.Settings.CheckUpdates && _updates.Due) await _updates.CheckAsync();
        // Told once per release, and not in the middle of a game.
        if (_quitting || !_recorder.Settings.CheckUpdates || _updates.Newer is not { } release || _recorder.Settings.UpdateSeen == release.Name || ForegroundApp.IsFullscreen) return;
        await _recorder.ApplyAsync(_recorder.Settings with { UpdateSeen = release.Name });
        _recorder.Notify($"Jarvis {release.Name} is available", "Open Jarvis to install it.", false);
    }

    private void FinishUpdate()
    {
        if (_recorder.IsRecording) { _updates.Say("The update is ready. Stop the recording, then choose Update again."); return; }
        (Update, StartAgain) = (true, _window is { IsVisible: true } ? "" : "--tray");
        Quit();
    }

    private void ToggleWindow()
    {
        if (_window is { IsVisible: true, IsActive: true }) _window.Close(); else ShowWindow();
    }

    private void ShowWindow()
    {
        if (_quitting) return; // finishing a clip can take a while
        if (_window is null)
        {
            var window = _window = new MainWindow(_recorder, _hotkeys, _voice, _updates);
            if (_place is { } place)
            {
                window.Tabs.SelectedIndex = place.Page;
                if (place.Bounds.IntersectsWith(new(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight)))
                {
                    window.WindowStartupLocation = WindowStartupLocation.Manual;
                    (window.Left, window.Top, window.Width, window.Height) = (place.Bounds.Left, place.Bounds.Top, place.Bounds.Width, place.Bounds.Height);
                }
                window.WindowState = place.State;
            }
            window.Closing += (_, e) =>
            {
                if (_quitting) return;
                _tray.ExplainOnce();
                if (window.OwnedWindows.Count > 0) { e.Cancel = true; window.Hide(); return; } // may be working on a clip
                _place = (window.RestoreBounds, window.WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal, window.Tabs.SelectedIndex);
            };
            // Jarvis spends most of its life without a window, so its memory goes back to Windows.
            window.Closed += (_, _) =>
            {
                _window = null;
                // Not during a recording: the pause could cost it a frame.
                if (!_quitting && !_recorder.IsRecording) Dispatcher.BeginInvoke(() => GC.Collect(2, GCCollectionMode.Aggressive, true, true), DispatcherPriority.ApplicationIdle);
            };
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private async void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        _errands.Stop();
        _updates.Dispose();
        _tray.Dispose();
        _indicator.Close();
        _hotkeys.Dispose();
        _voice.Dispose();
        _window?.Close();
        await _recorder.ShutdownAsync();
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Signing out: close the recording's file while there is still time.
        Task.Run(_recorder.FinishBeforeSignOut).Wait(4000);
        base.OnSessionEnding(e);
    }
}
