namespace Jarvis;

/// <summary>Small text log at %LOCALAPPDATA%\Jarvis\jarvis.log. Never leaves the PC.</summary>
public static class Log
{
    private static readonly Lock Gate = new();
    public static readonly string Path = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Jarvis", "jarvis.log");
    public static bool ToConsole;

    public static void Write(string message)
    {
        lock (Gate)
        {
            if (ToConsole) { Console.WriteLine("    log: " + message); return; }
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                if (File.Exists(Path) && new FileInfo(Path).Length > 1_000_000) File.Move(Path, Path + ".old", true);
                File.AppendAllText(Path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}");
            }
            catch { /* logging must never take the app down */ }
        }
    }
}
