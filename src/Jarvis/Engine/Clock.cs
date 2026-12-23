using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Jarvis.Engine;

/// <summary>
/// One timeline for everything: QueryPerformanceCounter in 100 ns units.
/// WASAPI reports packet times in the same unit, which is what keeps audio and video in sync.
/// </summary>
public static class Clock
{
    public const long Second = 10_000_000;

    public static long Now
    {
        get
        {
            long t = Stopwatch.GetTimestamp(), f = Stopwatch.Frequency;
            return t / f * Second + t % f * Second / f;
        }
    }
}

/// <summary>Sleeps until a point on <see cref="Clock"/> with sub-millisecond accuracy.</summary>
public sealed class PrecisionTimer : IDisposable
{
    private readonly nint _handle;

    public PrecisionTimer()
    {
        const uint highResolution = 0x2, allAccess = 0x1F0003;
        _handle = CreateWaitableTimerExW(0, 0, highResolution, allAccess); // Windows 10 1803+
        if (_handle == 0) _handle = CreateWaitableTimerExW(0, 0, 0, allAccess);
    }

    public void WaitUntil(long time)
    {
        long left = time - Clock.Now;
        if (left <= 0) return;
        long due = -left;
        if (_handle == 0 || !SetWaitableTimer(_handle, in due, 0, 0, 0, false)) { Thread.Sleep((int)(left / 10_000) + 1); return; }
        WaitForSingleObject(_handle, 1000);
    }

    public void Dispose() { if (_handle != 0) CloseHandle(_handle); }

    [DllImport("kernel32")] private static extern nint CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);
    [DllImport("kernel32")] private static extern bool SetWaitableTimer(nint timer, in long due, int period, nint callback, nint arg, bool resume);
    [DllImport("kernel32")] private static extern uint WaitForSingleObject(nint handle, uint ms);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
}
