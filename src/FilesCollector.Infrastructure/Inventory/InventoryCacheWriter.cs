using FilesCollector.Core.Inventory;
using Microsoft.Extensions.Logging;

namespace FilesCollector.Infrastructure.Inventory;

/// <summary>
/// Writes inventory snapshots to the cache with a delay: changes that keep coming (a build,
/// a checkout applied path by path) lead to one write after they settle, not to one per change.
/// </summary>
/// <remarks>
/// Thread-safe. One snapshot waits per scan root (a newer one of the same root replaces it).
/// Writes run on a timer thread (or on the caller's thread for <see cref="Flush"/>) one at a
/// time. The waiting snapshots are taken only by the writer that holds the turn, so they are
/// written in the order they were scheduled: a snapshot is never written over a newer one of its root.
/// </remarks>
public sealed class InventoryCacheWriter : IDisposable
{
    /// <summary>The default pause between the last change and the write.</summary>
    public static readonly TimeSpan DefaultDelay = TimeSpan.FromSeconds(5);

    private readonly IFileInventoryStore _store;
    private readonly ILogger _logger;
    private readonly TimeSpan _delay;
    private readonly ITimer _timer;
    private readonly object _syncRoot = new();
    private readonly object _writeLock = new();
    private readonly Dictionary<string, FileInventorySnapshot> _pending = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public InventoryCacheWriter(IFileInventoryStore store, ILogger logger, TimeSpan? delay = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(logger);
        _store = store;
        _logger = logger;
        _delay = delay ?? DefaultDelay;
        _timer = (timeProvider ?? TimeProvider.System).CreateTimer(_ => WritePending(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>True while a snapshot waits to be written.</summary>
    public bool HasPending
    {
        get
        {
            lock (_syncRoot)
            {
                return _pending.Count > 0;
            }
        }
    }

    /// <summary>Writes <paramref name="snapshot"/> after the delay, replacing a snapshot of the same root still waiting; the delay starts over.</summary>
    public void Schedule(FileInventorySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _pending[snapshot.RootPath] = snapshot;
            _timer.Change(_delay, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Writes the waiting snapshots now, on the calling thread (when the window closes).</summary>
    public void Flush()
    {
        lock (_syncRoot)
        {
            if (!_disposed)
            {
                _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
        }

        WritePending();
    }

    /// <summary>Stops the timer; snapshots still waiting are not written (call <see cref="Flush"/> first to keep them).</summary>
    public void Dispose()
    {
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _pending.Clear();
        }

        _timer.Dispose();
    }

    private void WritePending()
    {
        // The turn first, then the snapshots: a writer that took snapshots cannot be overtaken
        // by one that takes newer snapshots later. Scheduling is not held up by a slow write.
        lock (_writeLock)
        {
            List<FileInventorySnapshot> pending;
            lock (_syncRoot)
            {
                pending = [.. _pending.Values];
                _pending.Clear();
            }

            foreach (var snapshot in pending)
            {
                try
                {
                    _store.Save(snapshot);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(exception, "The inventory cache of {RootPath} could not be written.", snapshot.RootPath);
                }
            }
        }
    }
}
