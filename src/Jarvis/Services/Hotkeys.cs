using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace Jarvis;

public enum Shortcut { Save, Record, Screenshot, Replay, Microphone, Webcam, Open, Short }

/// <summary>
/// System-wide shortcuts through RegisterHotKey. Windows delivers these even when a fullscreen or elevated
/// game has focus, and no keyboard hook is involved, so anti-cheat has nothing to object to.
/// </summary>
public sealed class Hotkeys : IDisposable
{
    private const int WmHotkey = 0x0312;
    private readonly HwndSource _window = new(new HwndSourceParameters("Jarvis hotkeys") { ParentWindow = -3 }); // message-only

    public event Action<Shortcut>? Pressed;

    /// <summary>Which shortcuts another app already owns, in words, or null.</summary>
    public string? Problem { get; private set; }

    public Hotkeys() => _window.AddHook((nint _, int message, nint id, nint _, ref bool handled) =>
    {
        if (message != WmHotkey) return 0;
        handled = true;
        Pressed?.Invoke((Shortcut)(int)id - 1);
        return 0;
    });

    public static string? Get(Settings s, Shortcut which) => which switch
    {
        Shortcut.Save => s.SaveHotkey, Shortcut.Record => s.RecordHotkey, Shortcut.Screenshot => s.ScreenshotHotkey,
        Shortcut.Replay => s.ReplayHotkey, Shortcut.Microphone => s.MicrophoneHotkey, Shortcut.Webcam => s.WebcamHotkey, Shortcut.Short => s.ShortHotkey, _ => s.OpenHotkey,
    };

    public static Settings With(Settings s, Shortcut which, string? keys) => which switch
    {
        Shortcut.Save => s with { SaveHotkey = keys }, Shortcut.Record => s with { RecordHotkey = keys }, Shortcut.Screenshot => s with { ScreenshotHotkey = keys },
        Shortcut.Replay => s with { ReplayHotkey = keys }, Shortcut.Microphone => s with { MicrophoneHotkey = keys }, Shortcut.Webcam => s with { WebcamHotkey = keys }, Shortcut.Short => s with { ShortHotkey = keys }, _ => s with { OpenHotkey = keys },
    };

    /// <summary>First choice, then stand-ins. NVIDIA's overlay takes most first choices on gaming PCs.
    /// The stand-ins avoid Ctrl+Alt with letters, which is how AltGr types characters on many keyboards.</summary>
    private static string[] Choices(Shortcut which) => which switch
    {
        Shortcut.Save => ["Alt+F10", "Ctrl+Alt+F10", "Ctrl+Shift+F10", "Ctrl+Alt+Shift+F10"],
        Shortcut.Record => ["Alt+F9", "Ctrl+Alt+F9", "Ctrl+Shift+F9", "Ctrl+Alt+Shift+F9"],
        Shortcut.Screenshot => ["Alt+F1", "Ctrl+Alt+F1", "Ctrl+Shift+F1", "Ctrl+Alt+Shift+F1"],
        Shortcut.Replay => ["Alt+Shift+F10", "Ctrl+Alt+F7", "Ctrl+Shift+F7", "Ctrl+Alt+Shift+F7"],
        Shortcut.Microphone => ["Alt+F8", "Ctrl+Alt+F8", "Ctrl+Shift+F8", "Ctrl+Alt+Shift+F8"],
        Shortcut.Short => ["Ctrl+Alt+F11", "Ctrl+Shift+F11", "Ctrl+Alt+Shift+F11"], // Alt+F11 belongs to Office
        Shortcut.Webcam => [], // no key switches a camera on until the user picks one
        _ => ["Alt+Z", "Ctrl+Alt+F6", "Ctrl+Shift+F6", "Ctrl+Alt+Shift+F6"],
    };

    /// <summary>Gives every shortcut that was never set (null) a combination no other app is using.</summary>
    public Settings FillIn(Settings s)
    {
        Suspend();
        var all = Enum.GetValues<Shortcut>();
        foreach (var which in all.Where(w => Get(s, w) is not null)) Register(which, Get(s, which)!);
        foreach (var which in all.Where(w => Get(s, w) is null))
            s = With(s, which, Choices(which).FirstOrDefault(c => all.All(o => Get(s, o) != c) && Register(which, c)) ?? "");
        Apply(s);
        return s;
    }

    public void Apply(Settings s)
    {
        Suspend();
        var taken = Enum.GetValues<Shortcut>().Select(w => (w, Keys: Get(s, w) ?? "")).Where(x => x.Keys != "" && !Register(x.w, x.Keys)).Select(x => Pretty(x.Keys)).ToList();
        Problem = taken.Count == 0 ? null : $"Another app uses {string.Join(" and ", taken)}. Pick a different shortcut, or turn it off there.";
        if (Problem is not null) Log.Write(Problem);
    }

    /// <summary>Lets go of the shortcuts, so they can be typed into the shortcut picker.</summary>
    public void Suspend()
    {
        foreach (var which in Enum.GetValues<Shortcut>()) UnregisterHotKey(_window.Handle, (int)which + 1);
    }

    private bool Register(Shortcut which, string text)
    {
        if (!TryParse(text, out var modifiers, out var key)) return false;
        const uint noRepeat = 0x4000;
        return RegisterHotKey(_window.Handle, (int)which + 1, (uint)modifiers | noRepeat, (uint)KeyInterop.VirtualKeyFromKey(key));
    }

    /// <summary>Windows' code for a key, or 0 if it has none that can be watched.</summary>
    public static int VirtualKey(string? key) =>
        Enum.TryParse(key, true, out Key k) && k is not (Key.ImeProcessed or Key.DeadCharProcessed) ? KeyInterop.VirtualKeyFromKey(k) : 0;

    /// <summary>What <see cref="Engine.AudioCapture.TalkKey"/> should be. A key that can't be watched keeps the microphone shut, never open.</summary>
    internal static int TalkKey(Settings s) => !s.PushToTalk ? 0 : VirtualKey(s.TalkKey) is > 0 and var key ? key : -1;

    public static bool TryParse(string text, out ModifierKeys modifiers, out Key key)
    {
        (modifiers, key) = (ModifierKeys.None, Key.None);
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        foreach (string p in parts[..^1])
            switch (p.ToLowerInvariant())
            {
                case "ctrl": modifiers |= ModifierKeys.Control; break;
                case "alt": modifiers |= ModifierKeys.Alt; break;
                case "shift": modifiers |= ModifierKeys.Shift; break;
                case "win": modifiers |= ModifierKeys.Windows; break;
                default: return false;
            }
        return Enum.TryParse(parts[^1], true, out key) && key != Key.None;
    }

    /// <summary>The stored form, or null if this cannot be a shortcut: a bare letter would be swallowed everywhere.</summary>
    public static string? Format(ModifierKeys m, Key key)
    {
        if (key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.None or Key.System or Key.ImeProcessed or Key.DeadCharProcessed) return null;
        bool standsAlone = key is >= Key.F1 and <= Key.F24 or Key.Pause or Key.Scroll or Key.Insert or Key.PrintScreen;
        if (!standsAlone && (m & ~ModifierKeys.Shift) == 0) return null;
        return (m.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") + (m.HasFlag(ModifierKeys.Alt) ? "Alt+" : "") + (m.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") + (m.HasFlag(ModifierKeys.Windows) ? "Win+" : "") + key;
    }

    /// <summary>"Ctrl+D5" reads better as "Ctrl + 5".</summary>
    public static string Pretty(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "None";
        var parts = text.Split('+');
        string k = parts[^1];
        parts[^1] = k switch
        {
            ['D', >= '0' and <= '9'] => k[1..],
            "Snapshot" or "PrintScreen" => "Print Screen",
            "Scroll" => "Scroll Lock",
            _ when k.StartsWith("NumPad") => "Num " + k[6..],
            "OemPlus" => "=", "OemMinus" => "-", "OemComma" => ",", "OemPeriod" => ".", "Oem3" or "OemTilde" => "`",
            "Oem1" or "OemSemicolon" => ";", "Oem2" or "OemQuestion" => "/", "Oem5" or "OemPipe" => "\\",
            "OemOpenBrackets" or "Oem4" => "[", "Oem6" or "OemCloseBrackets" => "]", "Oem7" or "OemQuotes" => "'",
            _ => k,
        };
        return string.Join(" + ", parts);
    }

    public void Dispose() { Suspend(); _window.Dispose(); }

    [DllImport("user32")] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32")] private static extern bool UnregisterHotKey(nint window, int id);
}
