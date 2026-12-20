using Microsoft.Extensions.Logging;

namespace FilesCollector.Infrastructure.Inventory;

/// <summary>How the paths of file system changes are collected before they are handed over.</summary>
public sealed record InventoryChangeBatchOptions
{
    /// <summary>A batch is handed over when no change has arrived for this long.</summary>
    public TimeSpan QuietPeriod { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Changes that never pause are still handed over this long after the first one.</summary>
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>More paths than this in one batch (a checkout, an unpacked archive): a walk of the whole root is cheaper.</summary>
    public int MaxPaths { get; init; } = 5000;
}

/// <summary>The paths of a batch of file system changes under the scan root.</summary>
public sealed class InventoryChangesEventArgs(IReadOnlyList<string> paths) : EventArgs
{
    public IReadOnlyList<string> Paths { get; } = paths;
}

/// <summary>
/// Watches the scan root. The paths of relevant changes (see <see cref="InventoryChangeFilter"/>)
/// are collected and handed over in batches (<see cref="ChangesDetected"/>), to be applied to
/// the inventory one by one; a walk of the whole root (<see cref="RefreshRequested"/>) is
/// requested only when changes were lost (the watcher's buffer overflowed), when a batch
/// grows too large, and, optionally, periodically (see <see cref="InventoryRefreshScheduler"/>).
/// </summary>
/// <remarks>
/// Report every walk, automatic or manual, with <see cref="NotifyRefreshStarted"/> and
/// <see cref="NotifyRefreshCompleted"/>: the timing of the next request depends on them, and
/// a walk covers the changes collected before it starts. Both events are raised on a timer thread.
/// </remarks>
public sealed class InventoryMonitor : IDisposable
{
    // The largest buffer Windows allows; it keeps overflows rare during large checkouts.
    private const int WatcherBufferSize = 64 * 1024;

    private readonly ILogger _logger;
    private readonly InventoryRefreshScheduler _scheduler;
    private readonly InventoryChangeBatchOptions _batchOptions;
    private readonly TimeProvider _timeProvider;
    private readonly ITimer _batchTimer;
    private readonly object _syncRoot = new();
    private readonly HashSet<string> _pendingPaths = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? _firstPendingChange;
    private DateTimeOffset? _lastPendingChange;

    // Changes were lost or too many came: a walk has been requested, and it will see them.
    private bool _isWalkRequested;
    private FileSystemWatcher? _watcher;
    private InventoryChangeFilter? _filter;
    private bool _disposed;

    public InventoryMonitor(ILogger logger, InventoryRefreshSchedulerOptions? options = null, TimeProvider? timeProvider = null, InventoryChangeBatchOptions? batchOptions = null)
    {
        ArgumentNullException.ThrowIfNull(logger);

        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _batchOptions = batchOptions ?? new InventoryChangeBatchOptions();
        _scheduler = new InventoryRefreshScheduler(options, _timeProvider);
        _scheduler.RefreshRequested += (_, e) => RefreshRequested?.Invoke(this, e);
        _batchTimer = _timeProvider.CreateTimer(OnBatchTimer, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Raised on a timer thread when the whole root should be walked.</summary>
    public event EventHandler<InventoryRefreshRequestedEventArgs>? RefreshRequested;

    /// <summary>Raised on a timer thread with the paths changed since the previous batch.</summary>
    public event EventHandler<InventoryChangesEventArgs>? ChangesDetected;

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

    /// <summary>Stops watching; pending requests and changes are dropped. The periodic interval is kept for the next start.</summary>
    public void Stop()
    {
        FileSystemWatcher? watcher;
        lock (_syncRoot)
        {
            watcher = _watcher;
            _watcher = null;
            _filter = null;
            ClearPendingChanges();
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

    /// <summary>A walk started: it sees every change made before this moment, so the changes collected so far are dropped.</summary>
    public void NotifyRefreshStarted()
    {
        lock (_syncRoot)
        {
            ClearPendingChanges();
        }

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
        _batchTimer.Dispose();
        _scheduler.Dispose();
    }

    /// <summary>Collects a changed path; used by the watcher and by tests.</summary>
    internal void AddChange(string path)
    {
        var walk = false;
        lock (_syncRoot)
        {
            if (_disposed || _isWalkRequested)
            {
                return;
            }

            _pendingPaths.Add(path);
            if (_pendingPaths.Count > _batchOptions.MaxPaths)
            {
                ClearPendingChanges();
                _isWalkRequested = true;
                walk = true;
            }
            else
            {
                var now = _timeProvider.GetUtcNow();
                _firstPendingChange ??= now;
                _lastPendingChange = now;
                RescheduleBatch(now);
            }
        }

        if (walk)
        {
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("More than {MaxPaths} paths changed at once; the inventory will be walked.", _batchOptions.MaxPaths);
            }

            _scheduler.NotifyChanged();
        }
    }

    /// <summary>Changes were lost (the watcher's buffer overflowed): the root must be walked.</summary>
    internal void ReportLostChanges()
    {
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            ClearPendingChanges();
            _isWalkRequested = true;
        }

        _scheduler.NotifyChanged();
    }

    private void OnChanged(object sender, FileSystemEventArgs e)
    {
        if (GetCurrentFilter(sender) is { } filter && filter.IsRelevant(e.FullPath))
        {
            AddChange(e.FullPath);
        }
    }

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        // Both ends count: the old path leaves the inventory, the new one joins it (a move out
        // of an ignored folder, or into one, changes only one of them).
        if (GetCurrentFilter(sender) is not { } filter)
        {
            return;
        }

        if (filter.IsRelevant(e.OldFullPath))
        {
            AddChange(e.OldFullPath);
        }

        if (filter.IsRelevant(e.FullPath))
        {
            AddChange(e.FullPath);
        }
    }

    private void OnError(object sender, ErrorEventArgs e)
    {
        if (GetCurrentFilter(sender) is null)
        {
            return;
        }

        // Usually a buffer overflow: some changes were lost, so the root must be walked.
        _logger.LogWarning(e.GetException(), "The file system watcher reported an error; the inventory will be walked.");
        ReportLostChanges();
    }

    private void OnBatchTimer(object? state)
    {
        string[] paths;
        lock (_syncRoot)
        {
            if (_disposed || _pendingPaths.Count == 0 || _firstPendingChange is not { } first || _lastPendingChange is not { } last)
            {
                return;
            }

            var now = _timeProvider.GetUtcNow();
            if (BatchDue(first, last) > now)
            {
                RescheduleBatch(now);
                return;
            }

            paths = [.. _pendingPaths];
            ClearPendingChanges();
        }

        ChangesDetected?.Invoke(this, new InventoryChangesEventArgs(paths));
    }

    private DateTimeOffset BatchDue(DateTimeOffset first, DateTimeOffset last)
    {
        var quiet = last + _batchOptions.QuietPeriod;
        var latest = first + _batchOptions.MaxDelay;
        return quiet < latest ? quiet : latest;
    }

    private void RescheduleBatch(DateTimeOffset now)
    {
        if (_firstPendingChange is { } first && _lastPendingChange is { } last)
        {
            var delay = BatchDue(first, last) - now;
            _batchTimer.Change(delay > TimeSpan.Zero ? delay : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Drops the collected paths (called under the lock).</summary>
    private void ClearPendingChanges()
    {
        _pendingPaths.Clear();
        _firstPendingChange = null;
        _lastPendingChange = null;
        _isWalkRequested = false;
        if (!_disposed)
        {
            _batchTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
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
