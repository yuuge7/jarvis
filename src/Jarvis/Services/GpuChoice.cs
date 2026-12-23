using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Jarvis;

/// <summary>
/// On PCs with two GPUs, Windows assigns each app to one of them. An app on the wrong one cannot capture the
/// screen or cannot use that GPU's video encoder. This writes the per-app setting found under
/// Settings > System > Display > Graphics so that Jarvis runs on the GPU its screen is wired to. Games are unaffected.
/// </summary>
public static unsafe class GpuChoice
{
    private const string Key = @"Software\Microsoft\DirectX\UserGpuPreferences";

    /// <summary>
    /// Windows reads the setting once, when a process first loads DirectX, so call this before that.
    /// True if the setting had to change, which later on means Jarvis has to be started again.
    /// </summary>
    /// <param name="display">Device name such as \\.\DISPLAY1, or null for the main display.</param>
    public static bool Prepare(string? display)
    {
        try
        {
            if (Environment.ProcessPath is not { } exe || Owner(display) is not { } gpu) return false;
            int role = Role(gpu);
            if (role == 0) return false; // not a two-GPU laptop, or Windows does not say
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            string old = key.GetValue(exe) as string ?? "", next = With(old, role);
            if (next == old) return false;
            key.SetValue(exe, next);
            return true;
        }
        catch (Exception e) { Log.Write($"GPU preference not set: {e.Message}"); return false; }
    }

    /// <summary>The entry may hold other options, which stay as they are.</summary>
    internal static string With(string entry, int preference) =>
        string.Concat(entry.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(o => !o.StartsWith("GpuPreference=", StringComparison.OrdinalIgnoreCase)).Append($"GpuPreference={preference}").Select(o => o + ";"));

    /// <summary>The GPU a display is wired to. DirectX itself reports whichever GPU the app was assigned to instead.</summary>
    internal static long? Owner(string? display)
    {
        const uint activePaths = 2;
        const int pathSize = 72, modeSize = 64, nameSize = 84, insufficientBuffer = 122;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (GetDisplayConfigBufferSizes(activePaths, out uint pathCount, out uint modeCount) != 0) return null;
            var paths = new byte[pathSize * Math.Max(1, pathCount)];
            var modes = new byte[modeSize * Math.Max(1, modeCount)];
            int result;
            fixed (byte* p = paths) fixed (byte* m = modes) result = QueryDisplayConfig(activePaths, ref pathCount, p, ref modeCount, m, 0);
            if (result == insufficientBuffer) continue; // a monitor was plugged in just now
            if (result != 0) return null;

            long? main = null;
            for (int at = 0; at < pathCount * pathSize; at += pathSize)
            {
                long gpu = BitConverter.ToInt64(paths, at);
                uint source = BitConverter.ToUInt32(paths, at + 8), mode = BitConverter.ToUInt32(paths, at + 12);
                if (display is not null)
                {
                    var name = new byte[nameSize]; // DISPLAYCONFIG_SOURCE_DEVICE_NAME
                    BitConverter.TryWriteBytes(name.AsSpan(0), 1);
                    BitConverter.TryWriteBytes(name.AsSpan(4), nameSize);
                    BitConverter.TryWriteBytes(name.AsSpan(8), gpu);
                    BitConverter.TryWriteBytes(name.AsSpan(16), source);
                    fixed (byte* n = name) result = DisplayConfigGetDeviceInfo(n);
                    if (result == 0 && Encoding.Unicode.GetString(name, 20, 64).TrimEnd('\0') == display) return gpu;
                }
                if (mode < modeCount && BitConverter.ToInt64(modes, (int)mode * modeSize + 28) == 0) main ??= gpu; // the main display sits at 0,0
            }
            return main;
        }
        return null;
    }

    /// <summary>1 for the integrated GPU of a pair, 2 for the dedicated one (the values Windows uses in the setting), otherwise 0.</summary>
    internal static int Role(long gpu)
    {
        var open = new OpenAdapter { Luid = gpu };
        if (D3DKMTOpenAdapterFromLuid(ref open) != 0) return 0;
        try
        {
            const int adapterType = 15;
            uint flags = 0;
            var query = new AdapterQuery { Adapter = open.Adapter, Type = adapterType, Data = &flags, Size = sizeof(uint) };
            if (D3DKMTQueryAdapterInfo(ref query) != 0) return 0;
            return (flags & 1 << 5) != 0 ? 1 : (flags & 1 << 4) != 0 ? 2 : 0;
        }
        finally { D3DKMTCloseAdapter(ref open.Adapter); }
    }

    private struct OpenAdapter { public long Luid; public uint Adapter; }
    private struct AdapterQuery { public uint Adapter; public int Type; public void* Data; public uint Size; }

    [DllImport("user32")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32")] private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, byte* paths, ref uint modeCount, byte* modes, nint topology);
    [DllImport("user32")] private static extern int DisplayConfigGetDeviceInfo(byte* request);
    [DllImport("gdi32")] private static extern int D3DKMTOpenAdapterFromLuid(ref OpenAdapter open);
    [DllImport("gdi32")] private static extern int D3DKMTQueryAdapterInfo(ref AdapterQuery query);
    [DllImport("gdi32")] private static extern int D3DKMTCloseAdapter(ref uint adapter);
}
