using System.Runtime.InteropServices;
using Vortice.DXGI;

namespace Jarvis.Engine;

/// <summary>A connected monitor and the graphics adapter that drives it.</summary>
public sealed record Display(string DeviceName, string Label, string AdapterName, long AdapterLuid, int Width, int Height, bool IsPrimary, nint Monitor)
{
    /// <summary>
    /// Asks DXGI, not WinForms, because capture has to run on the adapter the monitor is plugged into.
    /// On laptops that is usually the integrated GPU even while games render on the NVIDIA or AMD one.
    /// </summary>
    public static List<Display> All()
    {
        var list = new List<Display>();
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
        {
            using (adapter)
                for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
                    using (output)
                    {
                        var d = output.Description;
                        if (!d.AttachedToDesktop) continue;
                        var r = d.DesktopCoordinates;
                        bool primary = r.Left == 0 && r.Top == 0;
                        list.Add(new Display(d.DeviceName, "", adapter.Description1.Description, LuidOf(adapter), r.Right - r.Left, r.Bottom - r.Top, primary, d.Monitor));
                    }
        }
        return list.OrderByDescending(d => d.IsPrimary).ThenBy(d => d.DeviceName)
            .Select((d, i) => d with { Label = $"Display {i + 1}{(d.IsPrimary ? " (main)" : "")}, {d.Width} × {d.Height}" }).ToList();
    }

    internal static long LuidOf(IDXGIAdapter1 adapter)
    {
        var luid = adapter.Description1.Luid;
        return MemoryMarshal.Cast<Vortice.Luid, long>(new ReadOnlySpan<Vortice.Luid>(in luid))[0];
    }

    internal static IDXGIAdapter1? FindAdapter(long luid)
    {
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
        {
            if (LuidOf(adapter) == luid) return adapter;
            adapter.Dispose();
        }
        return null;
    }
}
