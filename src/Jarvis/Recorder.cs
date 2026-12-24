using System.Globalization;
using System.Windows.Threading;
using Jarvis.Engine;

namespace Jarvis;

/// <summary>
/// The app's one recorder. Starts, restarts and stops the engine to match the settings, and turns user
/// actions into files. Lives on the UI thread; slow work happens elsewhere.
/// </summary>
public sealed class Recorder
{
    private readonly Dispatcher _ui;
    private readonly SemaphoreSlim _lifecycle = new(1);
    private readonly DispatcherTimer _watch;
    private ReplayEngine? _engine;
    private string? _recordingPath;
    private bool _saving, _checkDisplays, _closing;
    private int _unwell;
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase); // every one handed out, written yet or not
    private long _gameSeen = long.MinValue / 2, _sizeSeen;

    public Settings Settings { get; private set; }
    public ReplayEngine? Engine => _engine;
    public bool IsRecording => _recordingPath is not null;
    /// <summary>Whether instant replay should be capturing right now.</summary>
    private bool ReplayWanted => Settings.ReplayOn && (!Settings.OnlyInGames || Clock.Now - _gameSeen < Clock.Second * 60);
    /// <summary>Instant replay is on, but holds back until a fullscreen game starts.</summary>
    public bool IsWaiting => Settings.ReplayOn && Settings.OnlyInGames && _engine is null;
    public nint MonitorHandle => _engine?.Display.Monitor ?? 0;

    public event Action? Changed;
    public event Action<string>? FileSaved;
    /// <summary>The display to record is wired to another GPU than Jarvis runs on, which only a fresh start can change.</summary>
    public event Action? WrongGpu;

    public Recorder(Settings settings, Dispatcher ui)
    {
        (Settings, _ui) = (settings, ui);
        _watch = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => Watch(), ui);
    }

    public void Start() => _ = ReconcileAsync(false);

    public Task ApplyAsync(Settings next)
    {
        bool restart = Settings.NeedsRestart(next), toggled = (Settings.ReplayOn, Settings.OnlyInGames) != (next.ReplayOn, next.OnlyInGames);
        Settings = next;
        next.Save();
        _engine?.SetAudio(next);
        _engine?.SetCamera(next);
        if (_engine is { } engine) engine.Pointer = next.Pointer;
        Changed?.Invoke();
        return restart || toggled ? ReconcileAsync(restart) : Task.CompletedTask;
    }

    /// <summary>Makes the engine match what is wanted: running if replay is on or a recording needs it.</summary>
    private async Task ReconcileAsync(bool restart)
    {
        await _lifecycle.WaitAsync();
        try
        {
            bool wanted = (ReplayWanted || IsRecording) && !_closing;
            if (_engine is { } old && (restart || !wanted))
            {
                bool broken = old.State == EngineState.Failed;
                if (IsRecording) await StopRecordingAsync(broken ? $"{old.Problem} Everything up to then was kept." : restart ? "Capture had to start over." : null, broken);
                _engine = null;
                await Task.Run(old.Dispose);
                Tidy();
            }
            if (_engine is null && !_closing && !IsRecording && await Task.Run(() => GpuChoice.Prepare(Settings.Display)))
            {
                _ = _ui.BeginInvoke(() => WrongGpu?.Invoke());
                return;
            }
            if (_engine is null && wanted)
            {
                var settings = Settings;
                var displays = await Task.Run(Display.All);
                var display = displays.Find(d => d.DeviceName == settings.Display) ?? displays.FirstOrDefault();
                if (display is null) return; // no monitor at all; Watch tries again
                _engine = new ReplayEngine(settings, display);
                _engine.Changed += () => _ui.BeginInvoke(() => Changed?.Invoke());
                _engine.RecordingFailed += reason => _ui.BeginInvoke(() =>
                {
                    string? path = _recordingPath;
                    _recordingPath = null;
                    Notify("Recording stopped", reason, true);
                    if (path is not null && File.Exists(path)) FileSaved?.Invoke(path);
                    Changed?.Invoke();
                    _ = ReconcileAsync(false);
                });
            }
        }
        catch (Exception e) { Log.Write($"Could not start capture: {e}"); }
        finally { _lifecycle.Release(); Changed?.Invoke(); }
    }

    /// <summary>Hands memory back to Windows after something large is gone. Not during a recording: the pause could cost it a frame.</summary>
    public void Tidy() => _ui.BeginInvoke(() => { if (!IsRecording) GC.Collect(2, GCCollectionMode.Aggressive, true, true); }, DispatcherPriority.ApplicationIdle);

    public void DisplaysChanged() => _checkDisplays = true;

    /// <summary>Recovers from driver resets, unplugged monitors and permanent resolution changes.</summary>
    private async void Watch()
    {
        if (_closing) return;
        if (Settings.RecordLimit is > 0 and var minutes && _engine is { IsRecording: true } running && running.RecordingLength.TotalMinutes >= minutes)
            await StopRecordingAsync($"It reached {(minutes % 60 == 0 ? minutes == 60 ? "1 hour" : $"{minutes / 60} hours" : $"{minutes} minutes")}, the limit in your settings.");
        if (Settings.DiskLimit > 0 && _engine is { IsRecording: true } && _recordingPath is { } path && Clock.Now - _sizeSeen > 15 * Clock.Second)
        {
            _sizeSeen = Clock.Now;
            if (await IsFullAsync(path + ".partial") && _recordingPath == path) await StopRecordingAsync(LimitReached, true);
        }
        if (Settings is { ReplayOn: true, OnlyInGames: true } && ForegroundApp.IsFullscreen) _gameSeen = Clock.Now;
        if (_engine is null) { if (ReplayWanted) await ReconcileAsync(false); return; }
        if (!ReplayWanted && !IsRecording) { await ReconcileAsync(false); return; }

        _unwell = _engine.State is EngineState.Failed or EngineState.Interrupted ? _unwell + 1 : 0;
        if (_engine.State == EngineState.Failed && _unwell >= 2) { _unwell = 0; await ReconcileAsync(true); return; }

        if (!_checkDisplays && _unwell < 2) return;
        // A game may be holding a lower resolution on purpose; the engine scales that. Only follow lasting changes.
        if (IsRecording || ForegroundApp.IsFullscreen) return;
        _checkDisplays = false;
        var (now, using_) = (await Task.Run(Display.All), _engine?.Display);
        if (using_ is null || now.Count == 0) return;
        var wanted = now.Find(d => d.DeviceName == Settings.Display) ?? now[0];
        if ((wanted.DeviceName, wanted.Width, wanted.Height, wanted.AdapterLuid) != (using_.DeviceName, using_.Width, using_.Height, using_.AdapterLuid))
            await ReconcileAsync(true);
    }

    /// <param name="seconds">How much to keep, or null for all of it.</param>
    public async Task SaveClipAsync(int? seconds = null)
    {
        if (_saving) return;
        if (IsWaiting)
        {
            Notify("Nothing to save yet", "Instant replay is set to capture only while a fullscreen game runs.", true);
            return;
        }
        if (!Settings.ReplayOn || _engine is not { } engine)
        {
            Notify("Instant replay is off", "Turn it on in Jarvis to save the last moments.", true);
            return;
        }
        _saving = true;
        using var unfinished = Unfinished.Begin();
        try
        {
            string path = NewPath("");
            await CheckLimitAsync();
            var length = await engine.SaveAsync(path, Math.Min(seconds ?? int.MaxValue, Settings.ReplaySeconds), Settings.FreshAfterSave);
            Saved("Clip saved", path, $"{Describe(length)}, {GameOf(path)}");
        }
        catch (Exception e)
        {
            Log.Write($"Save failed: {e}");
            Notify("Clip not saved", Explain(e), true);
        }
        finally { _saving = false; }
    }

    public Task ToggleRecordingAsync() => IsRecording ? StopRecordingAsync(null) : StartRecordingAsync();

    private async Task StartRecordingAsync()
    {
        string path = _recordingPath = NewPath(" recording");
        try
        {
            await CheckLimitAsync();
            await ReconcileAsync(false);
            var engine = _engine ?? throw new InvalidOperationException("No display to record.");
            await Task.Run(() => engine.StartRecording(path));
            Notify("Recording started", Settings.RecordHotkey is { Length: > 0 } keys ? $"{Hotkeys.Pretty(keys)} stops it." : "Stop it from the Jarvis window.", false);
        }
        catch (Exception e)
        {
            Log.Write($"Recording did not start: {e}");
            _recordingPath = null;
            Notify("Recording did not start", Explain(e), true);
            await ReconcileAsync(false);
        }
        Changed?.Invoke();
    }

    /// <param name="because">Shown if it was not the user who stopped it.</param>
    /// <param name="problem">Something broke, so say it even if messages are off.</param>
    public async Task StopRecordingAsync(string? because, bool problem = false)
    {
        if (_engine is not { } engine || _recordingPath is not { } path || !engine.IsRecording) return;
        _recordingPath = null;
        using var unfinished = Unfinished.Begin();
        Changed?.Invoke();
        try
        {
            var length = await engine.StopRecordingAsync();
            Saved("Recording saved", path, because ?? $"{Describe(length)}, {GameOf(path)}", problem);
        }
        catch (Exception e) { Notify("Recording stopped", Explain(e), true); }
        if (!ReplayWanted && _lifecycle.CurrentCount > 0) await ReconcileAsync(false);
    }

    public void FinishBeforeSignOut() { try { _engine?.StopRecordingAsync().Wait(3500); } catch { } }

    public async Task ShutdownAsync()
    {
        await StopRecordingAsync(null);
        // A long clip can take minutes on a slow drive, and is lost if Jarvis ends before it is written. The limit is for drives that hang.
        if (Unfinished.Any) Notify("Finishing your clip", "Jarvis closes once it is done.", false);
        for (long until = Clock.Now + 600 * Clock.Second; Unfinished.Any && Clock.Now < until;) await Task.Delay(100);
        _closing = true;
        _watch.Stop();
        await ReconcileAsync(false);
    }

    public void Do(Shortcut which)
    {
        switch (which)
        {
            case Shortcut.Save: _ = SaveClipAsync(); break;
            case Shortcut.Short: _ = SaveClipAsync(Settings.ShortSeconds); break;
            case Shortcut.Record: _ = ToggleRecordingAsync(); break;
            case Shortcut.Screenshot: _ = ScreenshotAsync(); break;
            case Shortcut.Replay:
                _ = ApplyAsync(Settings with { ReplayOn = !Settings.ReplayOn });
                Notify(Settings.ReplayOn ? "Instant replay is on" : "Instant replay is off", Settings.ReplayOn ? $"{Hotkeys.Pretty(Settings.SaveHotkey)} saves the last {MainWindow.Duration(Settings.ReplaySeconds)}." : IsRecording ? "The recording carries on." : "Nothing is being captured.", false);
                break;
            case Shortcut.Microphone:
                _ = ApplyAsync(Settings with { Microphone = !Settings.Microphone });
                Notify(Settings.Microphone ? "Microphone is on" : "Microphone is off", Settings.Microphone ? Settings.PushToTalk ? $"Hold {Hotkeys.Pretty(Settings.TalkKey)} to talk." : "Clips now include your voice." : "Clips no longer include your voice.", false);
                break;
            case Shortcut.Webcam:
                _ = ApplyAsync(Settings with { Webcam = !Settings.Webcam });
                Notify(Settings.Webcam ? "Webcam is on" : "Webcam is off", Settings.Webcam ? "Clips now show you." : "Clips no longer show you.", false);
                break;
        }
    }

    /// <summary>Spoken commands say which way to switch, so saying one twice does no harm.</summary>
    public void Do(VoiceCommand which)
    {
        switch (which)
        {
            case VoiceCommand.Save: Do(Shortcut.Save); break;
            case VoiceCommand.Short: Do(Shortcut.Short); break;
            case VoiceCommand.Screenshot: Do(Shortcut.Screenshot); break;
            case VoiceCommand.Record when IsRecording: Notify("Already recording", "Nothing changed.", false); break;
            case VoiceCommand.Stop when !IsRecording: Notify("Nothing is being recorded", "There was no recording to stop.", false); break;
            default: Do(Shortcut.Record); break;
        }
    }

    public async Task ScreenshotAsync()
    {
        using var unfinished = Unfinished.Begin();
        try
        {
            string path = NewPath("", Settings.JpegScreenshots ? ".jpg" : ".png");
            await CheckLimitAsync();
            await _lifecycle.WaitAsync(); // so the engine cannot start or stop halfway
            Still still;
            try
            {
                if (_engine is { } engine) still = await engine.StillAsync();
                else
                {
                    var settings = Settings;
                    still = await Task.Run(() =>
                    {
                        var displays = Display.All();
                        return Still.Take(displays.Find(d => d.DeviceName == settings.Display) ?? displays.FirstOrDefault() ?? throw new InvalidOperationException("No display to capture."));
                    });
                }
            }
            finally { _lifecycle.Release(); }
            await Task.Run(() => still.Save(path));
            Saved("Screenshot saved", path, GameOf(path));
        }
        catch (Exception e)
        {
            Log.Write($"Screenshot failed: {e}");
            Notify("Screenshot not saved", Explain(e), true);
        }
    }

    /// <summary>Refuses to go past the user's limit. Jarvis never deletes clips to make room.</summary>
    private async Task CheckLimitAsync()
    {
        if (await IsFullAsync()) throw new InvalidOperationException(LimitReached);
    }

    private string LimitReached => $"Your clips have reached the {Settings.DiskLimit} GB limit. Delete some or raise it in Settings.";

    /// <param name="unfinished">The file of a running recording.</param>
    private async Task<bool> IsFullAsync(string? unfinished = null)
    {
        var (folder, limit) = (Settings.Folder, Settings.DiskLimit * 1_000_000_000L);
        return limit > 0 && await Task.Run(() => ClipLibrary.SizeOf(folder, unfinished)) >= limit;
    }

    private void Saved(string title, string path, string detail, bool problem = false)
    {
        bool copied = Settings.CopyNew && ClipLibrary.Copy(path);
        Notify(title, copied ? $"{detail.TrimEnd('.')}. Copied, ready to paste." : detail, problem);
        FileSaved?.Invoke(path);
    }

    private static string GameOf(string path) => new ClipFile(path, default, 0, null).Game ?? "";

    internal void Notify(string title, string detail, bool problem)
    {
        if (problem || Settings.ShowMessages) Toast.Show(title, detail, MonitorHandle, problem, Settings.MessageCorner, Settings.MessageSeconds);
        if (Settings.SaveSound) Chime.Play(problem, Settings.SoundVolume);
    }

    /// <summary>Clips\Game name\Game name 2026-01-31 21.05.09.mp4, one folder per game like ShadowPlay unless switched off.</summary>
    internal string NewPath(string kind, string type = ".mp4")
    {
        string name = ForegroundApp.Current() is { Fullscreen: true, Name: { } n } ? n : "Desktop";
        string stem = Path.Combine(Settings.Folder, Settings.GameFolders ? name : "", $"{name} {DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture)}{kind}"), path = stem + type;
        // Two files can begin within a second, the second before the first is on disk.
        for (int i = 2; File.Exists(path) || File.Exists(path + ".partial") || !_names.Add(path); i++) path = $"{stem} ({i}){type}";
        return path;
    }

    private static string Explain(Exception e) => e switch
    {
        InvalidOperationException => e.Message,
        UnauthorizedAccessException => "Windows blocked writing to the clips folder. Choose another one.",
        _ when e is IOException || (uint)e.HResult is 0x80070070 or 0x80070005 or 0x80070003 =>
            (uint)e.HResult == 0x80070070 ? "The drive is full. Free up space or choose another clips folder."
            : (uint)e.HResult is 0x80070005 or 0x80070003 ? "Can't write to the clips folder. Choose another one." : e.Message,
        _ => "Something went wrong writing the file. Details are in the log.",
    };

    internal static string Describe(TimeSpan t) => t.TotalSeconds < 60 ? $"{t.TotalSeconds:0} seconds" : t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
}
