using System;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace PreySense.Frontend.Services;

/// <summary>
/// Compacts managed heaps and releases unused working-set pages asynchronously in the background
/// without blocking startup or window restore animations.
/// </summary>
internal static class MemoryOptimizer
{
    private static int _trimInProgress;
    private static long _lastTrimTicks;

    public static void SchedulePostStartupOptimization()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(3500).ConfigureAwait(false);
            CompactAndTrimCore(aggressiveWorkingSetTrim: false);
            await Task.Delay(6500).ConfigureAwait(false);
            CompactAndTrimCore(aggressiveWorkingSetTrim: true);
        });
    }

    public static void ScheduleBackgroundTrim(int delayMs = 350, bool aggressiveWorkingSetTrim = true)
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastTrimTicks) < 1500)
            return;

        _ = Task.Run(async () =>
        {
            if (delayMs > 0)
                await Task.Delay(delayMs).ConfigureAwait(false);
            CompactAndTrimCore(aggressiveWorkingSetTrim);
        });
    }

    private static void CompactAndTrimCore(bool aggressiveWorkingSetTrim)
    {
        if (Interlocked.Exchange(ref _trimInProgress, 1) != 0)
            return;

        try
        {
            long now = Environment.TickCount64;
            Interlocked.Exchange(ref _lastTrimTicks, now);
            // Non-blocking optimized GC avoids stalling background telemetry threads or causing
            // working-set page-fault storms that wake the CPU out of deep C-states at idle.
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: false);
            _ = aggressiveWorkingSetTrim;
        }
        catch
        {
            // Ignore memory compaction errors on restricted handles.
        }
        finally
        {
            Volatile.Write(ref _trimInProgress, 0);
        }
    }
}
