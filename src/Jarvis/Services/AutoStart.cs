using Microsoft.Win32;

namespace Jarvis;

/// <summary>"Start with Windows", kept where Task Manager's Startup tab can see it.</summary>
public static class AutoStartEntry
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "Jarvis";
    private static string Command => $"\"{Environment.ProcessPath}\" --tray";

    public static bool Enabled
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue(Name) is string; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(Key);
            if (value) k.SetValue(Name, Command); else k.DeleteValue(Name, false);
        }
    }

    /// <summary>Follows the exe if it was moved.</summary>
    public static void Refresh()
    {
        try { if (Enabled) Enabled = true; } catch (Exception e) { Log.Write($"Startup entry: {e.Message}"); }
    }
}
