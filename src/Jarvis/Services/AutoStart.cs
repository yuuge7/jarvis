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

    /// <summary>
    /// Follows the exe if it was moved. While the program in the entry still exists, that one stays: a second copy that is
    /// only tried out, such as a build or a test, must not take its place.
    /// </summary>
    public static void Refresh()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(Key);
            if (k?.GetValue(Name) is string command && IsGone(command)) Enabled = true;
        }
        catch (Exception e) { Log.Write($"Startup entry: {e.Message}"); }
    }

    internal static bool IsGone(string command) => command.Split('"') is not [_, var program, ..] || !File.Exists(program);
}
