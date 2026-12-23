using System.Runtime.InteropServices;
using System.Windows;

namespace Jarvis;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // The new copy may only start once this one has let go of everything in Run.
        if (Run(args) is not { } again || Environment.ProcessPath is not { } exe) return;
        if (!again.Update) { Start(exe, again.Arguments); return; }
        bool swapped = false;
        try
        {
            Updates.Swap(exe);
            swapped = true;
            Start(exe, again.Arguments + " --updated");
        }
        catch (Exception e)
        {
            Log.Write($"Update not installed: {e.Message}");
            try { if (swapped) Updates.SwapBack(exe); Start(exe, again.Arguments + " --not-updated"); } catch (Exception x) { Log.Write($"Could not start again: {x.Message}"); }
        }
    }

    /// <summary>
    /// Not Process.Start: .NET would load it from this program's file at this point, and after an update that is another file.
    /// For the same reason nothing here may need more than the parts every .NET program has loaded from the start.
    /// </summary>
    private static unsafe void Start(string program, string arguments)
    {
        var info = stackalloc byte[104]; // STARTUPINFOW, all empty but its size
        new Span<byte>(info, 104).Clear();
        *(int*)info = 104;
        var made = stackalloc nint[3]; // PROCESS_INFORMATION: process, thread, both ids
        fixed (char* path = program, line = $"\"{program}\" {arguments}\0")
            if (CreateProcessW(path, line, 0, 0, 0, 0, 0, null, info, made) == 0) throw new IOException($"Windows did not start it, error {Marshal.GetLastPInvokeError()}.");
        CloseHandle(made[0]);
        CloseHandle(made[1]);
    }

    [DllImport("kernel32", ExactSpelling = true, SetLastError = true)] private static extern unsafe int CreateProcessW(char* program, char* line, nint processSecurity, nint threadSecurity, int inherit, uint flags, nint environment, char* folder, byte* info, nint* made);
    [DllImport("kernel32", ExactSpelling = true)] private static extern int CloseHandle(nint handle);

    /// <returns>How to start Jarvis again, or null to be done.</returns>
    private static (string Arguments, bool Update)? Run(string[] args)
    {
        using var single = new Mutex(true, @"Local\Jarvis.Running", out bool first);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Jarvis.Show");
        using var quit = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Jarvis.Quit");
        bool quitting = args.Contains("--quit"); // closes a running Jarvis cleanly, for scripts and before replacing the exe
        if (!first) { (quitting ? quit : show).Set(); return null; } // already running: bring that window up instead
        if (quitting) return null;

        GpuChoice.Prepare(Settings.Load().Display); // must come before WPF loads DirectX
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"Crash: {e.ExceptionObject}");
        try
        {
            Vortice.MediaFoundation.MediaFactory.MFStartup(false).CheckError();
        }
        catch (Exception e)
        {
            Log.Write($"Media Foundation missing: {e.Message}");
            MessageBox.Show("Jarvis needs Windows Media Foundation. On Windows N editions, install the Media Feature Pack from Settings > Optional features, then start Jarvis again.", "Jarvis", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        var app = new App(show, quit, startHidden: args.Contains("--tray")) { Updated = args.Contains("--updated") ? true : args.Contains("--not-updated") ? false : null };
        app.Run();
        GC.KeepAlive(single);
        return app.StartAgain is { } arguments ? (arguments, app.Update) : null;
    }
}
