using System.IO;
using System.IO.Pipes;
using System.Text;

namespace QuickFileWheel.Services;

/// <summary>
/// Single-instance coordination using Mutex + NamedPipeServerStream with 200ms debounce batching
/// so multi-file Explorer context menu launches are consolidated into a single invocation.
/// </summary>
public sealed class SingleInstanceService : IDisposable
{
    private const string DefaultMutexName = "QuickFileWheel_SingleInstance_Mutex";
    private const string DefaultPipeName = "QuickFileWheel_SingleInstance_Pipe";
    private const int DebounceMilliseconds = 200;

    private readonly string _pipeName;
    private readonly object _batchLock = new();
    private readonly List<string> _pendingPaths = [];
    private readonly HashSet<string> _pendingSeen = new(StringComparer.OrdinalIgnoreCase);

    private Mutex? _mutex;
    private CancellationTokenSource? _pipeCts;
    private CancellationTokenSource? _debounceCts;
    private bool _disposed;

    public SingleInstanceService(string pipeName = DefaultPipeName)
    {
        _pipeName = pipeName;
    }

    public event EventHandler<IReadOnlyList<string>>? FilesBatchReceived;
    public event EventHandler? PingReceived;

    public bool TryAcquirePrimaryInstance(string mutexName = DefaultMutexName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        for (int attempt = 0; attempt < 3; attempt++)
        {
            var candidate = new Mutex(initiallyOwned: true, name: mutexName, out bool createdNew);
            if (createdNew)
            {
                _mutex = candidate;
                StartPipeListener();
                return true;
            }

            candidate.Dispose();
            if (attempt < 2)
            {
                Thread.Sleep(120);
            }
        }

        return false;
    }

    public void NotifyPrimaryInstance(string[] args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out);
            client.Connect(timeout: 600);

            using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: false);
            string payload = args.Length == 0 ? "__PING__" : string.Join('\n', args);
            writer.Write(payload);
            writer.Flush();
        }
        catch (Exception)
        {
            // Ignore transient pipe errors if primary instance is exiting.
        }
    }

    public void EnqueueStartupArgs(string[] args)
    {
        if (args.Length > 0)
        {
            EnqueueIncomingArgs(args);
        }
    }

    private void StartPipeListener()
    {
        _pipeCts = new CancellationTokenSource();
        CancellationToken ct = _pipeCts.Token;

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var server = new NamedPipeServerStream(
                        _pipeName,
                        PipeDirection.In,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    _ = ReadClientAndCloseAsync(server, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception)
                {
                    await Task.Delay(100, ct).ConfigureAwait(false);
                }
            }
        }, ct);
    }

    private async Task ReadClientAndCloseAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        try
        {
            await using (server)
            {
                using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                string payload = await reader.ReadToEndAsync(ct).ConfigureAwait(false);

                string[] args = string.IsNullOrWhiteSpace(payload) || payload == "__PING__"
                    ? []
                    : payload.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

                EnqueueIncomingArgs(args);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception)
        {
            // Ignore malformed client disconnect.
        }
    }

    private void EnqueueIncomingArgs(string[] args)
    {
        List<string> validPaths = args
            .Select(a => a.Trim().Trim('"'))
            .Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)))
            .ToList();

        if (validPaths.Count == 0)
        {
            bool hasPending;
            lock (_batchLock)
            {
                hasPending = _pendingPaths.Count > 0;
            }

            if (!hasPending && args.Length == 0)
            {
                PingReceived?.Invoke(this, EventArgs.Empty);
            }

            return;
        }

        CancellationTokenSource nextCts;
        lock (_batchLock)
        {
            foreach (string path in validPaths)
            {
                if (_pendingSeen.Add(path))
                {
                    _pendingPaths.Add(path);
                }
            }

            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = new CancellationTokenSource();
            nextCts = _debounceCts;
        }

        _ = FlushBatchAfterDelayAsync(nextCts.Token);
    }

    private async Task FlushBatchAfterDelayAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(DebounceMilliseconds, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        IReadOnlyList<string> batch;
        lock (_batchLock)
        {
            if (_pendingPaths.Count == 0 || token.IsCancellationRequested)
            {
                return;
            }

            batch = _pendingPaths.ToList();
            _pendingPaths.Clear();
            _pendingSeen.Clear();
        }

        FilesBatchReceived?.Invoke(this, batch);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        lock (_batchLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;
        }

        _pipeCts?.Cancel();
        _pipeCts?.Dispose();
        _pipeCts = null;

        if (_mutex is not null)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Mutex not owned by current thread.
            }

            _mutex.Dispose();
            _mutex = null;
        }
    }
}
