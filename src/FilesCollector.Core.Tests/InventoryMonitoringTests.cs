using FilesCollector.Core.Presets;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.FileSystem;
using FilesCollector.Infrastructure.Inventory;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

public sealed class InventoryChangeFilterTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "profile"));
    private static readonly string ApplicationDirectory = Path.Combine(Root, "project", "files-collector");
    private static readonly string DataDirectory = Path.Combine(Root, "AppData", "Local", "FilesCollector");

    private readonly InventoryChangeFilter _filter = new(Root, [ApplicationDirectory, DataDirectory, string.Empty]);

    [Theory]
    [InlineData("project/src/Program.cs")]
    [InlineData("project")]
    [InlineData("project/.gitignore")]
    [InlineData("project/files-collector-notes.txt")]
    [InlineData("AppData/Local/FilesCollectorOld/file.txt")]
    [InlineData("project/bin/Debug/app.dll")]
    [InlineData("")]
    public void Changes_of_project_files_are_relevant(string relativePath)
    {
        _filter.IsRelevant(Path.Combine(Root, relativePath)).Should().BeTrue();
    }

    [Theory]
    [InlineData("AppData/Local/FilesCollector")]
    [InlineData("AppData/Local/FilesCollector/cache/inventory-0a1b.json")]
    [InlineData("AppData/Local/FilesCollector/cache/inventory-0a1b.json.tmp")]
    [InlineData("AppData/Local/FilesCollector/logs/files-collector-2026-12-14.log")]
    [InlineData("project/files-collector/outputs/report.md")]
    [InlineData("project/.git/index")]
    [InlineData("project/vendor/lib/.GIT/HEAD")]
    [InlineData("project/.svn/wc.db")]
    [InlineData("project/.hg/store/data")]
    [InlineData("project/.bzr/branch")]
    [InlineData("project/.vs/Project/v17/.suo")]
    [InlineData("project/.git")]
    public void Changes_of_program_data_and_service_folders_are_ignored(string relativePath)
    {
        _filter.IsRelevant(Path.Combine(Root, relativePath)).Should().BeFalse();
    }

    [Fact]
    public void Paths_outside_the_root_and_empty_paths_are_ignored()
    {
        _filter.IsRelevant(Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "elsewhere", "a.txt")).Should().BeFalse();
        _filter.IsRelevant(Root + "-sibling").Should().BeFalse();
        _filter.IsRelevant(string.Empty).Should().BeFalse();
    }

    [Fact]
    public void Root_with_a_trailing_separator_and_other_case_matches()
    {
        var filter = new InventoryChangeFilter(Root + Path.DirectorySeparatorChar, [DataDirectory.ToUpperInvariant()]);

        filter.RootPath.Should().Be(Root);
        filter.IsRelevant(Path.Combine(Root, "project", "a.txt")).Should().BeTrue();
        filter.IsRelevant(Path.Combine(DataDirectory, "cache", "x.json")).Should().BeFalse();
    }

    [Fact]
    public void Ignored_names_are_the_version_control_folders_and_vs()
    {
        InventoryChangeFilter.IgnoredDirectoryNames.Should().BeEquivalentTo([".git", ".svn", ".hg", ".bzr", ".vs"]);
    }
}

public sealed class InventoryRefreshSchedulerTests : IDisposable
{
    private readonly ManualTimeProvider _time = new();
    private readonly InventoryRefreshScheduler _scheduler;
    private readonly List<(TimeSpan At, InventoryRefreshReason Reason)> _requests = [];
    private readonly DateTimeOffset _start;

    public InventoryRefreshSchedulerTests()
    {
        _start = _time.GetUtcNow();
        _scheduler = new InventoryRefreshScheduler(new InventoryRefreshSchedulerOptions(), _time);
        _scheduler.RefreshRequested += (_, e) => _requests.Add((_time.GetUtcNow() - _start, e.Reason));
    }

    public void Dispose()
    {
        _scheduler.Dispose();
    }

    [Fact]
    public void A_change_leads_to_one_refresh_after_the_quiet_period()
    {
        _scheduler.NotifyChanged();
        _time.Advance(TimeSpan.FromSeconds(1.9));
        _requests.Should().BeEmpty();

        _time.Advance(TimeSpan.FromSeconds(10));

        _requests.Should().Equal((TimeSpan.FromSeconds(2), InventoryRefreshReason.FileSystemChange));
    }

    [Fact]
    public void A_burst_of_changes_leads_to_one_refresh_after_it_ends()
    {
        for (var second = 0; second < 10; second++)
        {
            _scheduler.NotifyChanged();
            _time.Advance(TimeSpan.FromSeconds(1));
        }

        _time.Advance(TimeSpan.FromSeconds(20));

        _requests.Should().Equal((TimeSpan.FromSeconds(11), InventoryRefreshReason.FileSystemChange));
    }

    [Fact]
    public void Changes_that_never_pause_still_refresh_after_the_maximum_delay()
    {
        for (var second = 0; second < 40; second++)
        {
            _scheduler.NotifyChanged();
            _time.Advance(TimeSpan.FromSeconds(1));
        }

        _requests.Select(request => request.At).Should().StartWith(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void Nothing_is_requested_while_a_refresh_runs_and_missed_changes_follow_after_the_cooldown()
    {
        _scheduler.NotifyRefreshStarted();
        _scheduler.NotifyChanged();
        _time.Advance(TimeSpan.FromMinutes(5));
        _requests.Should().BeEmpty();

        _scheduler.NotifyChanged();
        _time.Advance(TimeSpan.FromSeconds(1));
        _scheduler.NotifyRefreshCompleted(TimeSpan.FromSeconds(1));
        _time.Advance(TimeSpan.FromMinutes(1));

        // The changes made during the walk may be missing from it: one more refresh, after
        // the minimum cooldown of 10 seconds counted from the end of the walk.
        _requests.Should().Equal((TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(11), InventoryRefreshReason.FileSystemChange));
    }

    [Fact]
    public void A_slow_walk_makes_the_next_automatic_refresh_wait_longer()
    {
        _scheduler.NotifyRefreshStarted();
        _time.Advance(TimeSpan.FromSeconds(30));
        _scheduler.NotifyRefreshCompleted(TimeSpan.FromSeconds(30));

        _scheduler.NotifyChanged();
        _time.Advance(TimeSpan.FromMinutes(5));

        // Four times the walk: 120 seconds after it ended.
        _requests.Should().Equal((TimeSpan.FromSeconds(150), InventoryRefreshReason.FileSystemChange));
    }

    [Fact]
    public void Changes_before_a_refresh_starts_are_covered_by_it()
    {
        _scheduler.NotifyChanged();
        _scheduler.NotifyRefreshStarted();
        _time.Advance(TimeSpan.FromSeconds(5));
        _scheduler.NotifyRefreshCompleted(TimeSpan.FromSeconds(5));

        _time.Advance(TimeSpan.FromMinutes(10));

        _requests.Should().BeEmpty();
    }

    [Fact]
    public void Periodic_refresh_is_off_by_default_and_runs_at_its_interval_when_on()
    {
        _time.Advance(TimeSpan.FromHours(1));
        _requests.Should().BeEmpty();

        _scheduler.SetPeriodicInterval(TimeSpan.FromMinutes(5));
        _time.Advance(TimeSpan.FromMinutes(4));
        _requests.Should().BeEmpty();
        _time.Advance(TimeSpan.FromMinutes(1));
        _scheduler.NotifyRefreshStarted();
        _time.Advance(TimeSpan.FromMinutes(1));
        _scheduler.NotifyRefreshCompleted(TimeSpan.FromMinutes(1));
        _time.Advance(TimeSpan.FromMinutes(5));

        _requests.Should().Equal(
            (TimeSpan.FromMinutes(65), InventoryRefreshReason.Periodic),
            (TimeSpan.FromMinutes(71), InventoryRefreshReason.Periodic));
    }

    [Fact]
    public void Periodic_request_repeats_at_the_interval_if_nobody_refreshes()
    {
        _scheduler.SetPeriodicInterval(TimeSpan.FromMinutes(5));

        _time.Advance(TimeSpan.FromMinutes(16));

        _requests.Select(request => request.At).Should().Equal(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(15));
    }

    [Fact]
    public void Shortening_an_overdue_interval_refreshes_at_once_and_turning_it_off_stops_it()
    {
        _scheduler.SetPeriodicInterval(TimeSpan.FromMinutes(60));
        _time.Advance(TimeSpan.FromMinutes(20));

        _scheduler.SetPeriodicInterval(TimeSpan.FromMinutes(10));
        _time.Advance(TimeSpan.FromSeconds(1));
        _scheduler.SetPeriodicInterval(null);
        _time.Advance(TimeSpan.FromHours(3));

        _requests.Should().Equal((TimeSpan.FromMinutes(20), InventoryRefreshReason.Periodic));
    }

    [Fact]
    public void Reset_forgets_pending_changes()
    {
        _scheduler.NotifyChanged();

        _scheduler.Reset();
        _time.Advance(TimeSpan.FromMinutes(1));

        _requests.Should().BeEmpty();
    }

    [Fact]
    public void Disposed_scheduler_requests_nothing()
    {
        _scheduler.NotifyChanged();

        _scheduler.Dispose();
        _scheduler.Dispose();
        _scheduler.NotifyChanged();
        _time.Advance(TimeSpan.FromMinutes(1));

        _requests.Should().BeEmpty();
    }

    [Fact]
    public void Interval_must_be_positive()
    {
        _scheduler.Invoking(scheduler => scheduler.SetPeriodicInterval(TimeSpan.Zero)).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(-3, null)]
    [InlineData(1, 5)]
    [InlineData(4, 5)]
    [InlineData(5, 5)]
    [InlineData(30, 30)]
    public void Preset_minutes_map_to_an_interval_of_at_least_five_minutes(int minutes, int? expectedMinutes)
    {
        ScanOptions.ToInventoryRefreshInterval(minutes).Should().Be(expectedMinutes is { } value ? TimeSpan.FromMinutes(value) : null);
        new ScanOptions().InventoryRefreshMinutes.Should().Be(0);
    }
}

public sealed class InventoryMonitorTests : IDisposable
{
    private static readonly TimeSpan NoEventWindow = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan EventWaitLimit = TimeSpan.FromSeconds(10);

    // Fast timing; the logic itself is covered by InventoryRefreshSchedulerTests and the batch tests below.
    private static readonly InventoryRefreshSchedulerOptions FastOptions = new()
    {
        QuietPeriod = TimeSpan.FromMilliseconds(200),
        MaxDelay = TimeSpan.FromSeconds(2),
        MinimumCooldown = TimeSpan.Zero,
        CooldownFactor = 0
    };

    private static readonly InventoryChangeBatchOptions FastBatches = new()
    {
        QuietPeriod = TimeSpan.FromMilliseconds(100),
        MaxDelay = TimeSpan.FromMilliseconds(500)
    };

    private readonly string _profile = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"), "profile");
    private readonly SemaphoreSlim _walks = new(0);
    private readonly SemaphoreSlim _batches = new(0);
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _changedPaths = new();
    private readonly InventoryMonitor _monitor;

    public InventoryMonitorTests()
    {
        Directory.CreateDirectory(_profile);
        _monitor = new InventoryMonitor(new RecordingLogger(), FastOptions, batchOptions: FastBatches);
        _monitor.RefreshRequested += (_, _) => _walks.Release();
        _monitor.ChangesDetected += (_, e) =>
        {
            foreach (var path in e.Paths)
            {
                _changedPaths.Enqueue(path);
            }

            _batches.Release();
        };
    }

    public void Dispose()
    {
        _monitor.Dispose();
        _walks.Dispose();
        _batches.Dispose();
        var testRoot = Path.GetDirectoryName(_profile)!;
        if (Directory.Exists(testRoot))
        {
            Directory.Delete(testRoot, recursive: true);
        }
    }

    [Fact]
    public void Writing_the_cache_changes_nothing_when_the_root_is_the_user_profile()
    {
        // The normal (not portable) layout: the data directory is inside the profile.
        var applicationDirectory = Path.Combine(_profile, "Downloads", "files-collector");
        var project = Path.Combine(_profile, "source", "project");
        Directory.CreateDirectory(applicationDirectory);
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(Path.Combine(_profile, "AppData", "Local"));
        File.WriteAllText(Path.Combine(project, "Program.cs"), "class Program { }");
        var paths = new AppPaths(Path.Combine(applicationDirectory, "FilesCollector.exe"), Path.Combine(_profile, "AppData", "Local"));
        var store = new JsonFileInventoryStore(paths, new WindowsFileSystem());
        _monitor.Start(_profile, [paths.ApplicationDirectory, paths.LocalDataDirectory], periodicInterval: null).Should().BeTrue();

        // A walk writes the cache (and a log) into the data directory inside the root.
        for (var walk = 0; walk < 3; walk++)
        {
            _monitor.NotifyRefreshStarted();
            var snapshot = store.Refresh(_profile, [paths.ApplicationDirectory], false, null, CancellationToken.None);
            store.Save(snapshot);
            _monitor.NotifyRefreshCompleted(TimeSpan.FromMilliseconds(50));
            snapshot.Files.Should().Contain(file => file.RelativePath == "source/project/Program.cs");
        }

        Directory.CreateDirectory(paths.LogsDirectory);
        File.AppendAllText(Path.Combine(paths.LogsDirectory, "files-collector-2026-12-14.log"), "record");
        Directory.EnumerateFiles(paths.CacheDirectory).Should().NotBeEmpty("the cache was written inside the watched root");

        _batches.Wait(NoEventWindow).Should().BeFalse("writing the cache is no change of the inventory");
        _walks.CurrentCount.Should().Be(0, "nor does it start a walk");

        var added = Path.Combine(project, "Added.cs");
        File.WriteAllText(added, "class Added { }");
        _batches.Wait(EventWaitLimit).Should().BeTrue("a real change is reported");
        _changedPaths.Should().Contain(added);
        _walks.Wait(NoEventWindow).Should().BeFalse("a change is applied at its path, without a walk");
    }

    [Fact]
    public void Version_control_and_visual_studio_folders_are_ignored()
    {
        var git = Directory.CreateDirectory(Path.Combine(_profile, ".git")).FullName;
        var vs = Directory.CreateDirectory(Path.Combine(_profile, ".vs", "Project")).FullName;
        _monitor.Start(_profile, [], periodicInterval: null).Should().BeTrue();

        File.WriteAllText(Path.Combine(git, "index"), "git");
        File.WriteAllText(Path.Combine(vs, "state.suo"), "vs");
        _batches.Wait(NoEventWindow).Should().BeFalse();

        File.WriteAllText(Path.Combine(_profile, "README.md"), "changed");
        _batches.Wait(EventWaitLimit).Should().BeTrue();
        _changedPaths.Should().OnlyContain(path => Path.GetFileName(path) == "README.md");
    }

    [Fact]
    public void Moving_a_file_out_of_an_ignored_folder_reports_where_it_arrived()
    {
        var vs = Directory.CreateDirectory(Path.Combine(_profile, ".vs")).FullName;
        var source = Path.Combine(vs, "moved.txt");
        File.WriteAllText(source, "content");
        _monitor.Start(_profile, [], periodicInterval: null).Should().BeTrue();

        var destination = Path.Combine(_profile, "moved.txt");
        File.Move(source, destination);

        _batches.Wait(EventWaitLimit).Should().BeTrue();
        _changedPaths.Should().Contain(destination).And.NotContain(source);
    }

    [Fact]
    public void Renaming_reports_both_paths()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_profile, "old-name")).FullName;
        File.WriteAllText(Path.Combine(folder, "file.txt"), "content");
        _monitor.Start(_profile, [], periodicInterval: null).Should().BeTrue();

        var renamed = Path.Combine(_profile, "new-name");
        Directory.Move(folder, renamed);

        SpinWait.SpinUntil(() => _changedPaths.Contains(folder) && _changedPaths.Contains(renamed), EventWaitLimit).Should().BeTrue();
    }

    [Fact]
    public void Stopped_monitor_reports_nothing()
    {
        _monitor.Start(_profile, [], periodicInterval: null).Should().BeTrue();
        _monitor.IsWatching.Should().BeTrue();

        _monitor.Stop();
        File.WriteAllText(Path.Combine(_profile, "after-stop.txt"), "changed");

        _monitor.IsWatching.Should().BeFalse();
        _batches.Wait(NoEventWindow).Should().BeFalse();
        _walks.CurrentCount.Should().Be(0);
    }

    [Fact]
    public void Restarting_on_another_root_watches_only_the_new_one()
    {
        var first = Directory.CreateDirectory(Path.Combine(_profile, "first")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(_profile, "second")).FullName;
        _monitor.Start(first, [], periodicInterval: null).Should().BeTrue();

        _monitor.Start(second, [], periodicInterval: null).Should().BeTrue();
        File.WriteAllText(Path.Combine(first, "old-root.txt"), "changed");
        _batches.Wait(NoEventWindow).Should().BeFalse();

        File.WriteAllText(Path.Combine(second, "new-root.txt"), "changed");
        _batches.Wait(EventWaitLimit).Should().BeTrue();
        _changedPaths.Should().OnlyContain(path => path.StartsWith(second, StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_root_cannot_be_watched()
    {
        var missing = Path.Combine(_profile, "missing");

        _monitor.Start(missing, [], periodicInterval: null).Should().BeFalse();

        _monitor.IsWatching.Should().BeFalse();
    }
}

/// <summary>How the monitor batches changed paths and when it asks for a walk instead (on a manual clock).</summary>
public sealed class InventoryChangeBatchTests : IDisposable
{
    private static readonly InventoryRefreshSchedulerOptions ImmediateWalks = new()
    {
        QuietPeriod = TimeSpan.FromMilliseconds(1),
        MaxDelay = TimeSpan.FromMilliseconds(1),
        MinimumCooldown = TimeSpan.Zero,
        CooldownFactor = 0
    };

    private readonly ManualTimeProvider _time = new();
    private readonly InventoryMonitor _monitor;
    private readonly List<IReadOnlyList<string>> _batches = [];
    private int _walks;

    public InventoryChangeBatchTests()
    {
        _monitor = new InventoryMonitor(new RecordingLogger(), ImmediateWalks, _time, new InventoryChangeBatchOptions { MaxPaths = 5 });
        _monitor.ChangesDetected += (_, e) => _batches.Add(e.Paths);
        _monitor.RefreshRequested += (_, _) => _walks++;
    }

    public void Dispose()
    {
        _monitor.Dispose();
    }

    [Fact]
    public void Changes_are_handed_over_after_a_quiet_period()
    {
        _monitor.AddChange("/root/a.txt");
        _time.Advance(TimeSpan.FromMilliseconds(200));
        _monitor.AddChange("/root/b.txt");
        _time.Advance(TimeSpan.FromMilliseconds(299));
        _batches.Should().BeEmpty("changes are still coming");

        _time.Advance(TimeSpan.FromMilliseconds(1));

        _batches.Should().ContainSingle().Which.Should().BeEquivalentTo("/root/a.txt", "/root/b.txt");
        _walks.Should().Be(0);
    }

    [Fact]
    public void Changes_that_never_pause_are_handed_over_after_a_second()
    {
        for (var step = 0; step < 4; step++)
        {
            _monitor.AddChange($"/root/{step}.txt");
            _time.Advance(TimeSpan.FromMilliseconds(250));
        }

        _batches.Should().ContainSingle("a second after the first change the batch goes, though changes keep coming");
        _batches[0].Should().HaveCount(4);
    }

    [Fact]
    public void A_path_changed_twice_is_handed_over_once()
    {
        _monitor.AddChange("/root/a.txt");
        _monitor.AddChange("/root/A.TXT");
        _monitor.AddChange("/root/a.txt");
        _time.Advance(TimeSpan.FromSeconds(1));

        _batches.Should().ContainSingle().Which.Should().ContainSingle();
    }

    [Fact]
    public void Too_many_changes_at_once_lead_to_a_walk_instead()
    {
        for (var index = 0; index < 6; index++)
        {
            _monitor.AddChange($"/root/{index}.txt");
        }

        _time.Advance(TimeSpan.FromSeconds(1));

        _batches.Should().BeEmpty();
        _walks.Should().Be(1);
    }

    [Fact]
    public void Lost_changes_lead_to_a_walk_and_drop_the_collected_paths()
    {
        _monitor.AddChange("/root/a.txt");
        _monitor.ReportLostChanges();
        _monitor.AddChange("/root/b.txt");
        _time.Advance(TimeSpan.FromSeconds(1));

        _batches.Should().BeEmpty("the walk sees every change made before it starts");
        _walks.Should().Be(1);

        _monitor.NotifyRefreshStarted();
        _monitor.NotifyRefreshCompleted(TimeSpan.FromMilliseconds(10));
        _monitor.AddChange("/root/c.txt");
        _time.Advance(TimeSpan.FromSeconds(1));
        _batches.Should().ContainSingle().Which.Should().Equal("/root/c.txt");
    }

    [Fact]
    public void A_walk_that_starts_covers_the_changes_collected_before()
    {
        _monitor.AddChange("/root/a.txt");
        _monitor.NotifyRefreshStarted();
        _time.Advance(TimeSpan.FromSeconds(1));

        _batches.Should().BeEmpty();
    }
}

/// <summary>
/// A clock that moves only when the test says so; timers fire in order during <see cref="Advance"/>.
/// </summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly object _syncRoot = new();
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow()
    {
        lock (_syncRoot)
        {
            return _now;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        lock (_syncRoot)
        {
            _timers.Add(timer);
        }

        timer.Change(dueTime, period);
        return timer;
    }

    public void Advance(TimeSpan delta)
    {
        DateTimeOffset target;
        lock (_syncRoot)
        {
            target = _now + delta;
        }

        while (true)
        {
            ManualTimer? next;
            lock (_syncRoot)
            {
                next = _timers.Where(timer => timer.DueAt is { } due && due <= target).MinBy(timer => timer.DueAt);
                if (next is null)
                {
                    _now = target;
                    return;
                }

                _now = next.DueAt!.Value;
                next.DueAt = next.Period > TimeSpan.Zero && next.Period != Timeout.InfiniteTimeSpan ? _now + next.Period : null;
            }

            next.Fire();
        }
    }

    private sealed class ManualTimer : ITimer
    {
        private readonly ManualTimeProvider _owner;
        private readonly TimerCallback _callback;
        private readonly object? _state;

        public ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state)
        {
            _owner = owner;
            _callback = callback;
            _state = state;
        }

        public DateTimeOffset? DueAt { get; set; }

        public TimeSpan Period { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (_owner._syncRoot)
            {
                DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : _owner._now + dueTime;
                Period = period;
            }

            return true;
        }

        public void Fire()
        {
            _callback(_state);
        }

        public void Dispose()
        {
            lock (_owner._syncRoot)
            {
                DueAt = null;
                _owner._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
