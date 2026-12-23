using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Jarvis;

/// <summary>Works out what is in front, to file clips under the game's name.</summary>
public static class ForegroundApp
{
    public static (string? Name, bool Fullscreen) Current() => Look(out nint window) is { } full ? (NameOf(ProcessOf(window)), full) : default;

    /// <summary>Quicker than <see cref="Current"/>, which reads the name from the program's file.</summary>
    public static bool IsFullscreen => Look(out _) == true;

    /// <summary>Whether the window in front fills its display, or null if that is only the desktop.</summary>
    private static bool? Look(out nint window)
    {
        window = GetForegroundWindow();
        if (window == 0 || window == GetShellWindow()) return null;
        var cls = new StringBuilder(64);
        GetClassName(window, cls, cls.Capacity);
        if (cls.ToString() is "WorkerW" or "Progman" or "Shell_TrayWnd" or "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow") return null;

        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetWindowRect(window, out var r) || !GetMonitorInfoW(MonitorFromWindow(window, 2), ref info)) return null;
        var m = info.Monitor;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }

    /// <summary>Apps from the Microsoft Store often sit in a frame that belongs to Windows. The app itself is the window inside.</summary>
    internal static uint ProcessOf(nint window)
    {
        nint inside = FindWindowExW(window, 0, "Windows.UI.Core.CoreWindow", null);
        GetWindowThreadProcessId(inside != 0 ? inside : window, out uint pid);
        return pid;
    }

    internal static string? NameOf(uint pid)
    {
        const uint queryLimited = 0x1000; // allowed even for elevated and anti-cheat protected games
        nint process = OpenProcess(queryLimited, false, pid);
        if (process == 0) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            int length = buffer.Capacity;
            if (!QueryFullProcessImageNameW(process, 0, buffer, ref length)) return null;
            string path = buffer.ToString(), name = "";
            try
            {
                var v = FileVersionInfo.GetVersionInfo(path);
                name = Clean(string.IsNullOrWhiteSpace(v.FileDescription) ? v.ProductName : v.FileDescription);
            }
            catch { /* no version info */ }
            if (name.Length < 2) name = Clean(Path.GetFileNameWithoutExtension(path));
            return name.Length == 0 ? null : name;
        }
        finally { CloseHandle(process); }
    }

    /// <summary>Makes a legal folder name.</summary>
    internal static string Clean(string? name)
    {
        var bad = Path.GetInvalidFileNameChars();
        string s = new string((name ?? "").Where(c => !bad.Contains(c) && c is not ('™' or '®' or '©')).ToArray()).Trim(' ', '.');
        if (s.Length > 60) s = s[..60].Trim(' ', '.');
        return IsReserved(s) ? "_" + s : s;
    }

    /// <summary>Names of devices from the DOS days, which files still can't have.</summary>
    internal static bool IsReserved(string name)
    {
        string device = name.Split('.')[0].Trim().ToUpperInvariant();
        return device is "CON" or "PRN" or "AUX" or "NUL" || device.Length == 4 && (device.StartsWith("COM") || device.StartsWith("LPT")) && char.IsDigit(device[3]);
    }

    [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] internal struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }

    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern nint GetShellWindow();
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int max);
    [DllImport("user32")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32")] internal static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint FindWindowExW(nint parent, nint after, string cls, string? title);
    [DllImport("kernel32")] private static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(nint process, uint flags, StringBuilder name, ref int size);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
}
