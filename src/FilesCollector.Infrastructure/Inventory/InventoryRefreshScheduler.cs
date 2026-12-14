namespace FilesCollector.Infrastructure.Inventory;

public enum InventoryRefreshReason
{
    /// <summary>Files under the scan root changed.</summary>
    FileSystemChange,

    /// <summary>The periodic refresh interval elapsed.</summary>
    Periodic
}

public sealed class InventoryRefreshRequestedEventArgs : EventArgs
{
    public InventoryRefreshRequestedEventArgs(InventoryRefreshReason reason)
    {
        Reason = reason;
    }

    public InventoryRefreshReason Reason { get; }
}

public sealed record InventoryRefreshSchedulerOptions
{
    /// <summary>A refresh waits until no change has arrived for this long (a build or a checkout is one burst).</summary>
    public TimeSpan QuietPeriod { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Changes that never pause still cause a refresh after this long.</summary>
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Shortest pause between the end of a refresh and the next automatic one.</summary>
    public TimeSpan MinimumCooldown { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The pause after a refresh is also at least this many times its duration, so a slow
    /// walk of a large or busy tree cannot keep the disk occupied all the time.
    /// </summary>
    public double CooldownFactor { get; init; } = 4;
}

/// <summary>
/// Decides when the inventory is refreshed automatically: after file system changes and,
/// optionally, periodically.
/// </summary>
/// <remarks>
/// <para>
/// Changes are collected while they keep coming and lead to one refresh after a quiet
/// period (at most <see cref="InventoryRefreshSchedulerOptions.MaxDelay"/> after the first
/// change). Two automatic refreshes are separated by a cooldown that grows with the duration
/// of the walk. While a refresh runs nothing is requested; changes that arrive meanwhile may
/// have been missed by the walk, so they lead to another refresh after it.
/// </para>
/// <para>
/// The class is thread-safe. <see cref="RefreshRequested"/> is raised on a timer thread.
/// </para>
/// </remarks>
public sealed class InventoryRefreshScheduler : IDisposable
{
    private readonly object _syncRoot = new();
    private readonly TimeProvider _timeProvider;
    private readonly InventoryRefreshSchedulerOptions _options;
    private readonly ITimer _timer;
    private DateTimeOffset? _firstPendingChange;
    private DateTimeOffset? _lastPendingChange;
    private DateTimeOffset? _lastRefreshCompleted;
    private TimeSpan _lastRefreshDuration;
    private TimeSpan? _periodicInterval;
    private DateTimeOffset _periodicAnchor;
    private DateTimeOffset? _nextPeriodicRefresh;
    private bool _isRefreshing;
    private bool _disposed;

    public InventoryRefreshScheduler(InventoryRefreshSchedulerOptions? options = null, TimeProvider? timeProvider = null)
    {
        _options = options ?? new InventoryRefreshSchedulerOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _periodicAnchor = _timeProvider.GetUtcNow();
        _timer = _timeProvider.CreateTimer(OnTimer, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Raised on a timer thread when the inventory should be refreshed.</summary>
    public event EventHandler<InventoryRefreshRequestedEventArgs>? RefreshRequested;

    /// <summary>A relevant change was detected (or changes may have been missed).</summary>
    public void NotifyChanged()
    {
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            var now = _timeProvider.GetUtcNow();
            _firstPendingChange ??= now;
            _lastPendingChange = now;
            Reschedule(now);
        }
    }

    /// <summary>A refresh started, whatever started it. The walk sees every change made before this moment.</summary>
    public void NotifyRefreshStarted()
    {
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _isRefreshing = true;
            _firstPendingChange = null;
            _lastPendingChange = null;
            _nextPeriodicRefresh = null;
            Reschedule(_timeProvider.GetUtcNow());
        }
    }

    /// <summary>The refresh started last has finished, was cancelled or failed.</summary>
    public void NotifyRefreshCompleted(TimeSpan duration)
    {
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            var now = _timeProvider.GetUtcNow();
            _isRefreshing = false;
            _lastRefreshCompleted = now;
            _lastRefreshDuration = duration > TimeSpan.Zero ? duration : TimeSpan.Zero;
            _periodicAnchor = now;
            _nextPeriodicRefresh = now + _periodicInterval;
            Reschedule(now);
        }
    }

    /// <param name="interval">The period, or <see langword="null"/> to turn the periodic refresh off.</param>
    public void SetPeriodicInterval(TimeSpan? interval)
    {
        if (interval is { } value)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero, nameof(interval));
        }

        lock (_syncRoot)
        {
            if (_disposed || _periodicInterval == interval)
            {
                return;
            }

            var now = _timeProvider.GetUtcNow();
            if (_periodicInterval is null)
            {
                // Turned on: the first period starts now.
                _periodicAnchor = now;
            }

            _periodicInterval = interval;
            if (!_isRefreshing)
            {
                // Counted from the last refresh (or from turning the option on): a shorter
                // interval may make a refresh due right away.
                _nextPeriodicRefresh = interval is { } period ? Max(now, _periodicAnchor + period) : null;
            }

            Reschedule(now);
        }
    }

    /// <summary>Forgets pending changes and the refresh history, for example when the scan root changes.</summary>
    public void Reset()
    {
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            var now = _timeProvider.GetUtcNow();
            _firstPendingChange = null;
            _lastPendingChange = null;
            _lastRefreshCompleted = null;
            _lastRefreshDuration = TimeSpan.Zero;
            _isRefreshing = false;
            _periodicAnchor = now;
            _nextPeriodicRefresh = now + _periodicInterval;
            Reschedule(now);
        }
    }

    public void Dispose()
    {
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _timer.Dispose();
    }

    private void OnTimer(object? state)
    {
        InventoryRefreshReason reason;
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            var now = _timeProvider.GetUtcNow();
            var due = GetDueTime(out reason);
            if (due is null)
            {
                return;
            }

            if (due > now)
            {
                Reschedule(now);
                return;
            }

            // The request is issued: changes from now on need another refresh. The periodic
            // schedule restarts from now so that the request is not repeated if nobody starts a refresh.
            _firstPendingChange = null;
            _lastPendingChange = null;
            _periodicAnchor = now;
            _nextPeriodicRefresh = now + _periodicInterval;
            Reschedule(now);
        }

        RefreshRequested?.Invoke(this, new InventoryRefreshRequestedEventArgs(reason));
    }

    private DateTimeOffset? GetDueTime(out InventoryRefreshReason reason)
    {
        reason = InventoryRefreshReason.FileSystemChange;
        if (_isRefreshing)
        {
            return null;
        }

        DateTimeOffset? due = null;
        if (_firstPendingChange is { } first && _lastPendingChange is { } last)
        {
            var changeDue = Min(last + _options.QuietPeriod, first + _options.MaxDelay);
            if (_lastRefreshCompleted is { } completed)
            {
                var cooldown = Max(_options.MinimumCooldown, _lastRefreshDuration * _options.CooldownFactor);
                changeDue = Max(changeDue, completed + cooldown);
            }

            due = changeDue;
        }

        if (_nextPeriodicRefresh is { } periodic && (due is null || periodic < due))
        {
            due = periodic;
            reason = InventoryRefreshReason.Periodic;
        }

        return due;
    }

    private void Reschedule(DateTimeOffset now)
    {
        var due = GetDueTime(out _);
        var delay = due is { } value ? Max(TimeSpan.Zero, value - now) : Timeout.InfiniteTimeSpan;
        _timer.Change(delay, Timeout.InfiniteTimeSpan);
    }

    private static DateTimeOffset Min(DateTimeOffset left, DateTimeOffset right) => left < right ? left : right;

    private static DateTimeOffset Max(DateTimeOffset left, DateTimeOffset right) => left > right ? left : right;

    private static TimeSpan Max(TimeSpan left, TimeSpan right) => left > right ? left : right;
}
