using System.Runtime;
using System.Runtime.InteropServices;

namespace PhoneControl;

/// <summary>
/// Gives memory back to Windows after start-up and after windows close. Pock spends almost all of
/// its time idle, so pages that were only needed once (start-up, a closed window) shouldn't stay
/// in RAM.
/// </summary>
public static class MemoryTrim
{
    private static long _lastTicks;

    public static void Now()
    {
        // At most every few seconds, so closing several windows doesn't trigger a burst.
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastTicks) < 5000) return;
        Interlocked.Exchange(ref _lastTicks, now);
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            SetProcessWorkingSetSizeEx(GetCurrentProcess(), -1, -1, 0);
        }
        catch (Exception) { /* best effort */ }
    }

    /// <summary>Trim once after <paramref name="delay"/> (e.g. when start-up has settled).</summary>
    public static void After(TimeSpan delay) => _ = Task.Delay(delay).ContinueWith(_ => Now(), TaskScheduler.Default);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSizeEx(IntPtr process, nint min, nint max, uint flags);
}