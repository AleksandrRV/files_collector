using Microsoft.Extensions.Logging;

namespace FilesCollector.Infrastructure.Inventory;

/// <summary>
/// Watches the scan root and requests inventory refreshes: after relevant file system
/// changes (see <see cref="InventoryChangeFilter"/>) and, optionally, periodically (see
/// <see cref="InventoryRefreshScheduler"/>).
/// </summary>
/// <remarks>
/// Report every refresh, automatic or manual, with <see cref="NotifyRefreshStarted"/> and
/// <see cref="NotifyRefreshCompleted"/>: the timing of the next request depends on them.
/// <see cref="RefreshRequested"/> is raised on a timer thread.
/// </remarks>
public sealed class InventoryMonitor : IDisposable
{
    // The largest buffer Windows allows; it keeps overflows rare during large checkouts.
    private const int WatcherBufferSize = 64 * 1024;

    private readonly ILogger _logger;
    private readonly InventoryRefreshScheduler _scheduler;
    private readonly object _syncRoot = new();
    private FileSystemWatcher? _watcher;
    private InventoryChangeFilter? _filter;
    private bool _disposed;

    public InventoryMonitor(ILogger logger, InventoryRefreshSchedulerOptions? options = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(logger);

        _logger = logger;
        _scheduler = new InventoryRefreshScheduler(options, timeProvider);
        _scheduler.RefreshRequested += (_, e) => RefreshRequested?.Invoke(this, e);
    }

    public event EventHandler<InventoryRefreshRequestedEventArgs>? RefreshRequested;

    /// <summary>True when file system changes of the current root are being detected.</summary>
    public bool IsWatching
    {
        get
        {
            lock (_syncRoot)
            {
                return _watcher is not null;
            }
        }
    }

    /// <summary>
    /// Starts monitoring <paramref name="rootPath"/>. Monitoring of the previous root and its
    /// pending requests end.
    /// </summary>
    /// <param name="rootPath">The scan root.</param>
    /// <param name="ignoredDirectories">Directories whose changes never count (the program and its data directories).</param>
    /// <param name="periodicInterval">The periodic refresh interval, or <see langword="null"/> for none.</param>
    /// <returns>False when changes cannot be detected (the periodic refresh still works).</returns>
    public bool Start(string rootPath, IEnumerable<string> ignoredDirectories, TimeSpan? periodicInterval)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var filter = new InventoryChangeFilter(rootPath, ignoredDirectories);

        Stop();
        _scheduler.SetPeriodicInterval(periodicInterval);

        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(filter.RootPath)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
                InternalBufferSize = WatcherBufferSize
            };
            watcher.Changed += OnChanged;
            watcher.Created += OnChanged;
            watcher.Deleted += OnChanged;
            watcher.Renamed += OnRenamed;
            watcher.Error += OnError;
            lock (_syncRoot)
            {
                _watcher = watcher;
                _filter = filter;
            }

            watcher.EnableRaisingEvents = true;
            return true;
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            _logger.LogWarning(exception, "File system changes under {RootPath} cannot be detected.", filter.RootPath);
            lock (_syncRoot)
            {
                if (ReferenceEquals(_watcher, watcher))
                {
                    _watcher = null;
                    _filter = null;
                }
            }

            watcher?.Dispose();
            return false;
        }
    }

    /// <summary>Stops watching; pending requests are dropped. The periodic interval is kept for the next start.</summary>
    public void Stop()
    {
        FileSystemWatcher? watcher;
        lock (_syncRoot)
        {
            watcher = _watcher;
            _watcher = null;
            _filter = null;
        }

        if (watcher is not null)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }

        _scheduler.Reset();
    }

    public void SetPeriodicInterval(TimeSpan? interval)
    {
        _scheduler.SetPeriodicInterval(interval);
    }

    public void NotifyRefreshStarted()
    {
        _scheduler.NotifyRefreshStarted();
    }

    public void NotifyRefreshCompleted(TimeSpan duration)
    {
        _scheduler.NotifyRefreshCompleted(duration);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Stop();
        _disposed = true;
        _scheduler.Dispose();
    }

    private void OnChanged(object sender, FileSystemEventArgs e)
    {
        if (GetCurrentFilter(sender) is { } filter && filter.IsRelevant(e.FullPath))
        {
            _scheduler.NotifyChanged();
        }
    }

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        // A move out of an ignored folder (or into one) changes the inventory too.
        if (GetCurrentFilter(sender) is { } filter && (filter.IsRelevant(e.FullPath) || filter.IsRelevant(e.OldFullPath)))
        {
            _scheduler.NotifyChanged();
        }
    }

    private void OnError(object sender, ErrorEventArgs e)
    {
        if (GetCurrentFilter(sender) is null)
        {
            return;
        }

        // Usually a buffer overflow: some changes were lost, so a refresh is needed.
        _logger.LogWarning(e.GetException(), "The file system watcher reported an error; the inventory will be refreshed.");
        _scheduler.NotifyChanged();
    }

    /// <summary>The filter of the current root, or null for an event of a watcher that has been replaced.</summary>
    private InventoryChangeFilter? GetCurrentFilter(object sender)
    {
        lock (_syncRoot)
        {
            return ReferenceEquals(sender, _watcher) ? _filter : null;
        }
    }
}
