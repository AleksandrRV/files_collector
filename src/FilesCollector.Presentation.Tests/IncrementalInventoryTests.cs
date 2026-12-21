using System.Diagnostics;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Tests;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.FileSystem;
using FilesCollector.Infrastructure.Inventory;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// Step 19: a change on disk reaches the inventory in about a second, by reading only the
/// changed paths, and the cache is written a while later — at the latest when the window closes.
/// </summary>
public sealed class IncrementalInventoryTests : IDisposable
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    [Fact]
    public void A_new_file_appears_without_walking_the_disk()
    {
        RealInventoryStore? store = null;
        using var host = CreateHostAfterStartupRefresh(root => store = new RealInventoryStore(root, CacheDirectory));
        var added = Path.Combine(host.ProjectRoot, "src", "Added.cs");

        var stopwatch = Stopwatch.StartNew();
        File.WriteAllText(added, "class Added { }\n");
        host.RunPostedCallbacksUntil(() => Contains(host, "src/Added.cs"));
        stopwatch.Stop();
        host.WaitForPlan();

        stopwatch.Elapsed.Should().BeLessThan(TimeBudget.Of(TimeSpan.FromSeconds(3)), "changes are batched for at most a second (here {0} ms)", stopwatch.ElapsedMilliseconds);
        store!.RefreshedRoots.Should().ContainSingle("only the startup refresh walked the disk");
        store.AppliedChanges.Should().NotBeEmpty();
        host.ViewModel.Plan.FullCount.Should().Be(2);
        host.ViewModel.Inventory.Status.Should().Be("Inventory updated: 2 files");
    }

    [Fact]
    public void Deleting_and_renaming_are_applied_too()
    {
        RealInventoryStore? store = null;
        using var host = CreateHostAfterStartupRefresh(root => store = new RealInventoryStore(root, CacheDirectory));
        var docs = Path.Combine(host.ProjectRoot, "docs");
        Directory.CreateDirectory(docs);
        File.WriteAllText(Path.Combine(docs, "a.md"), "a");
        File.WriteAllText(Path.Combine(docs, "b.md"), "b");
        host.RunPostedCallbacksUntil(() => Contains(host, "docs/a.md") && Contains(host, "docs/b.md"));

        File.Move(Path.Combine(docs, "a.md"), Path.Combine(host.ProjectRoot, "a-moved.md"));
        Directory.Move(docs, Path.Combine(host.ProjectRoot, "documentation"));
        host.RunPostedCallbacksUntil(() => Contains(host, "a-moved.md") && Contains(host, "documentation/b.md") && !Contains(host, "docs/b.md") && !Contains(host, "docs/a.md"));

        File.Delete(Path.Combine(host.ProjectRoot, "src", "Program.cs"));
        host.RunPostedCallbacksUntil(() => !Contains(host, "src/Program.cs"));

        store!.RefreshedRoots.Should().ContainSingle();
        host.ViewModel.Inventory.Snapshot!.Files.Select(file => file.RelativePath).Should().Equal(
            store.Refresh(host.ProjectRoot, null, followReparsePoints: false, progress: null, CancellationToken.None).Files.Select(file => file.RelativePath),
            "the updated inventory is what a walk finds");
    }

    [Fact]
    public void Changes_read_while_a_walk_publishes_are_applied_to_the_new_inventory()
    {
        using var applying = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        GatedApplyStore? store = null;
        using var host = CreateHostAfterStartupRefresh(root => store = new GatedApplyStore(root, CacheDirectory, applying, release));

        File.WriteAllText(Path.Combine(host.ProjectRoot, "first.txt"), "1");
        host.RunPostedCallbacksUntil(() => applying.IsSet);

        // A walk replaces the snapshot while the change is applied to the old one.
        host.ViewModel.RefreshCommand.Execute(null);
        SpinWait.SpinUntil(() => store!.RefreshedRoots.Count == 2, WaitLimit).Should().BeTrue();
        host.RunPostedCallbacksUntil(() => !host.ViewModel.Inventory.IsRefreshing);
        var walked = host.ViewModel.Inventory.Snapshot;
        release.Set();
        host.RunPostedCallbacksUntil(() => store!.AppliedChanges.Count >= 2);
        Thread.Sleep(200);
        host.RunPendingCallbacks();

        store!.AppliedChanges.Should().HaveCount(2, "the paths are applied again, to the snapshot of the walk");
        host.ViewModel.Inventory.Snapshot.Should().BeSameAs(walked, "the walk already found the file, so nothing changed");
        Contains(host, "first.txt").Should().BeTrue();
    }

    [Fact]
    public void Closing_the_window_writes_the_cache_and_the_next_start_reads_it()
    {
        RealInventoryStore? store = null;
        var host = CreateHostAfterStartupRefresh(root => store = new RealInventoryStore(root, CacheDirectory));
        File.WriteAllText(Path.Combine(host.ProjectRoot, "late.txt"), "written just before closing");
        host.RunPostedCallbacksUntil(() => Contains(host, "late.txt"));
        store!.SavedSnapshots.Should().NotContain(snapshot => snapshot.Files.Any(file => file.RelativePath == "late.txt"), "the cache is written a few seconds after the last change");

        host.Dispose();

        store.SavedSnapshots.Should().Contain(snapshot => snapshot.Files.Any(file => file.RelativePath == "late.txt"));
        var cached = new RealInventoryStore(host.ProjectRoot, CacheDirectory).Load(host.ProjectRoot);
        cached!.Files.Select(file => file.RelativePath).Should().Equal("late.txt", "src/Program.cs");
    }

    private string CacheDirectory => Path.Combine(_testDirectory, "inventory-cache");

    private static bool Contains(ViewModelTestHost host, string relativePath)
    {
        return host.ViewModel.Inventory.Snapshot?.Files.Any(file => string.Equals(file.RelativePath, relativePath, StringComparison.Ordinal)) == true;
    }

    private ViewModelTestHost CreateHostAfterStartupRefresh(Func<string, ViewModelTestHost.StubInventoryStore> store)
    {
        var host = new ViewModelTestHost(_testDirectory, store);
        SpinWait.SpinUntil(() => host.Inventory.RefreshedRoots.Count == 1, WaitLimit).Should().BeTrue("the startup refresh runs once");
        host.RunPostedCallbacksUntil(() => !host.ViewModel.Inventory.IsRefreshing && host.ViewModel.Inventory.Snapshot is not null);
        host.WaitForPlan();
        return host;
    }

    /// <summary>The real store on the real disk, recording its calls.</summary>
    private class RealInventoryStore : ViewModelTestHost.StubInventoryStore
    {
        private readonly JsonFileInventoryStore _store;

        public RealInventoryStore(string projectRoot, string cacheDirectory)
            : base(new FileInventorySnapshot { RootPath = projectRoot })
        {
            _store = new JsonFileInventoryStore(new AppPaths(Path.Combine(cacheDirectory, "app", "FilesCollector.exe"), cacheDirectory), new WindowsFileSystem());
        }

        public override FileInventorySnapshot? Load(string rootPath)
        {
            LoadedRoots.Enqueue(rootPath);
            return _store.Load(rootPath);
        }

        public override void Save(FileInventorySnapshot snapshot)
        {
            SavedSnapshots.Enqueue(snapshot);
            _store.Save(snapshot);
        }

        public override FileInventorySnapshot ApplyChanges(FileInventorySnapshot snapshot, IReadOnlyCollection<string> changedPaths, IReadOnlyCollection<string>? excludedDirectories, CancellationToken cancellationToken)
        {
            AppliedChanges.Enqueue(changedPaths);
            return _store.ApplyChanges(snapshot, changedPaths, excludedDirectories, cancellationToken);
        }

        public override FileInventorySnapshot Refresh(string rootPath, IReadOnlyCollection<string>? excludedDirectories, bool followReparsePoints, IProgress<InventoryRefreshProgress>? progress, CancellationToken cancellationToken)
        {
            RefreshedRoots.Enqueue(rootPath);
            RefreshFollowArguments.Enqueue(followReparsePoints);
            return _store.Refresh(rootPath, excludedDirectories, followReparsePoints, progress, cancellationToken);
        }
    }

    /// <summary>Holds the first <see cref="IFileInventoryStore.ApplyChanges"/> until released.</summary>
    private sealed class GatedApplyStore : RealInventoryStore
    {
        private readonly ManualResetEventSlim _applying;
        private readonly ManualResetEventSlim _release;
        private int _calls;

        public GatedApplyStore(string projectRoot, string cacheDirectory, ManualResetEventSlim applying, ManualResetEventSlim release)
            : base(projectRoot, cacheDirectory)
        {
            _applying = applying;
            _release = release;
        }

        public override FileInventorySnapshot ApplyChanges(FileInventorySnapshot snapshot, IReadOnlyCollection<string> changedPaths, IReadOnlyCollection<string>? excludedDirectories, CancellationToken cancellationToken)
        {
            var result = base.ApplyChanges(snapshot, changedPaths, excludedDirectories, cancellationToken);
            if (Interlocked.Increment(ref _calls) == 1)
            {
                _applying.Set();
                _release.Wait(WaitLimit, cancellationToken);
            }

            return result;
        }
    }
}
