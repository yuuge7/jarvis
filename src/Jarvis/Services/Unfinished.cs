namespace Jarvis;

/// <summary>Counts files that are being written, because quitting in the middle would lose them.</summary>
public static class Unfinished
{
    private static int _count;

    public static bool Any => Volatile.Read(ref _count) > 0;

    /// <summary>Call when the work begins, and dispose the result when the file is complete or given up.</summary>
    public static IDisposable Begin()
    {
        Interlocked.Increment(ref _count);
        return new Work();
    }

    private sealed class Work : IDisposable
    {
        private int _over;
        public void Dispose() { if (Interlocked.Exchange(ref _over, 1) == 0) Interlocked.Decrement(ref _count); }
    }
}
