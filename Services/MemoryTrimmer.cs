using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;

namespace QuickFileWheel.Services;

/// <summary>
/// Debounces full compacting garbage collection (including LOH) and OS working-set trimming
/// so QuickFileWheel returns unused physical RAM while idling in the system tray.
/// </summary>
public sealed class MemoryTrimmer : IDisposable
{
    private readonly object _sync = new();
    private CancellationTokenSource? _pendingTrimCts;
    private bool _disposed;

    public void ScheduleTrim(int delayMs = 2000)
    {
        CancellationTokenSource nextCts;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _pendingTrimCts?.Cancel();
            _pendingTrimCts?.Dispose();
            _pendingTrimCts = new CancellationTokenSource();
            nextCts = _pendingTrimCts;
        }

        CancellationToken token = nextCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0)
                {
                    await Task.Delay(delayMs, token).ConfigureAwait(false);
                }

                token.ThrowIfCancellationRequested();
                TrimNow();
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer activity or shutdown.
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
            {
                // Ignore shutdown races.
            }
            finally
            {
                lock (_sync)
                {
                    if (ReferenceEquals(_pendingTrimCts, nextCts))
                    {
                        _pendingTrimCts = null;
                    }
                }

                nextCts.Dispose();
            }
        }, CancellationToken.None);
    }

    public static void TrimNow()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

        using Process current = Process.GetCurrentProcess();
        SetProcessWorkingSetSize(current.Handle, new IntPtr(-1), new IntPtr(-1));
    }

    public void Dispose()
    {
        CancellationTokenSource? toCancel;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            toCancel = _pendingTrimCts;
            _pendingTrimCts = null;
        }

        toCancel?.Cancel();
        toCancel?.Dispose();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(
        IntPtr hProcess,
        IntPtr dwMinimumWorkingSetSize,
        IntPtr dwMaximumWorkingSetSize);
}
