using FilesCollector.Core.Inventory;
using FilesCollector.Core.Presets;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// Step 4: the inventory is walked only when needed, and the window does not wait for the cache.
/// </summary>
public sealed class InventoryRefreshTests : IDisposable
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Startup_does_not_wait_for_the_inventory_cache()
    {
        using var gate = new ManualResetEventSlim();
        GatedInventoryStore? store = null;
        using var host = new ViewModelTestHost(
            _testDirectory,
            projectRoot => store = new GatedInventoryStore(ViewModelTestHost.CreateProjectSnapshot(projectRoot), gate),
            waitForInventoryCache: false);
        var viewModel = host.ViewModel;

        // The constructor returned although reading the cache is still blocked.
        viewModel.Inventory.IsLoadingCache.Should().BeTrue();
        viewModel.Tree.RootNodes.Should().ContainSingle("the tree is shown at once");
        viewModel.Export.GenerateReportCommand.CanExecute(null).Should().BeFalse("there is no inventory yet");
        store!.RefreshedRoots.Should().BeEmpty("the refresh follows the cache");

        gate.Set();
        host.RunPostedCallbacksUntil(() => !viewModel.Inventory.IsLoadingCache);
        host.WaitForPlan();

        viewModel.Plan.FullCount.Should().Be(1);
        viewModel.Export.GenerateReportCommand.CanExecute(null).Should().BeTrue();
        SpinWait.SpinUntil(() => !store.RefreshedRoots.IsEmpty, WaitLimit).Should().BeTrue("files may have changed while the program was closed");
        store.RefreshedRoots.Should().Equal(host.ProjectRoot);
    }

    [Fact]
    public void Refresh_updates_the_tree_in_place_and_walks_the_disk_once()
    {
        using var host = CreateHostAfterStartupRefresh();
        var viewModel = host.ViewModel;
        var root = viewModel.Tree.RootNodes.Single();
        var source = root.Children.Single(node => node.DisplayName == "src");
        source.IsExpanded = true;
        var program = source.Children.Single(node => node.DisplayName == "Program.cs");
        viewModel.Tree.SelectedNode = program;

        viewModel.RefreshCommand.Execute(null);
        viewModel.StatusText.Should().StartWith("Refreshing:");
        SpinWait.SpinUntil(() => host.Inventory.RefreshedRoots.Count == 2, WaitLimit).Should().BeTrue("F5 walks the folder again");
        host.RunPostedCallbacksUntil(() => !viewModel.Inventory.IsRefreshing && viewModel.StatusText.StartsWith("Refreshed", StringComparison.Ordinal));
        host.WaitForPlan();

        viewModel.Tree.RootNodes.Single().Should().BeSameAs(root, "F5 does not build a new tree");
        root.Children.Single(node => node.DisplayName == "src").Should().BeSameAs(source);
        source.IsExpanded.Should().BeTrue("the tree does not collapse");
        source.Children.Should().ContainSingle().Which.Should().BeSameAs(program);
        viewModel.Tree.SelectedNode.Should().BeSameAs(program);
        program.IsSelected.Should().BeTrue();
        viewModel.StatusText.Should().Be($"Refreshed: {host.ProjectRoot}");
        Thread.Sleep(300);
        host.Inventory.RefreshedRoots.Should().HaveCount(2, "one walk at startup, one for F5");
        host.Inventory.LoadedRoots.Should().ContainSingle("the cache of the open folder is not read again");
    }

    [Fact]
    public void Switching_to_a_preset_with_the_same_root_does_not_walk_the_disk()
    {
        using var host = CreateHostAfterStartupRefresh();
        var other = new Preset { Id = Guid.NewGuid(), Name = "Other", ScanRootPath = host.ProjectRoot };
        host.PresetRepository.Save(other);

        host.ViewModel.Presets.SelectedId = other.Id;

        host.ViewModel.Presets.ActiveName.Should().Be("Other");
        host.ViewModel.Plan.FullCount.Should().Be(1, "the inventory is kept");
        AssertNoFurtherDiskAccess(host);
    }

    [Fact]
    public void Preset_that_follows_links_on_the_same_root_refreshes_the_inventory()
    {
        using var host = CreateHostAfterStartupRefresh();
        var other = new Preset
        {
            Id = Guid.NewGuid(),
            Name = "With links",
            ScanRootPath = host.ProjectRoot,
            ScanOptions = new ScanOptions { FollowReparsePoints = true }
        };
        host.PresetRepository.Save(other);

        host.ViewModel.Presets.SelectedId = other.Id;

        SpinWait.SpinUntil(() => host.Inventory.RefreshFollowArguments.Contains(true), WaitLimit).Should().BeTrue();
        host.Inventory.LoadedRoots.Should().ContainSingle("the root did not change, so its cache is not read again");
    }

    [Fact]
    public void Cache_of_the_previous_root_that_arrives_late_is_not_used()
    {
        using var gate = new ManualResetEventSlim();
        using var host = new ViewModelTestHost(
            _testDirectory,
            projectRoot => new GatedInventoryStore(ViewModelTestHost.CreateProjectSnapshot(projectRoot), gate),
            waitForInventoryCache: false);
        var viewModel = host.ViewModel;
        var otherRoot = Path.Combine(_testDirectory, "other");
        Directory.CreateDirectory(otherRoot);

        viewModel.SetRoot(otherRoot);
        gate.Set();
        SpinWait.SpinUntil(() => host.Inventory.LoadedRoots.Count == 2, WaitLimit).Should().BeTrue();
        host.RunPostedCallbacksUntil(() => !viewModel.Inventory.IsLoadingCache);
        // Let the continuation of the first load (for the previous root) run as well.
        Thread.Sleep(100);
        host.RunPendingCallbacks();

        viewModel.ScanRoot.Should().Be(otherRoot);
        viewModel.Plan.FullCount.Should().Be(0, "the project inventory belongs to the previous root");
        viewModel.Inventory.Status.Should().NotBe("Inventory cache loaded: 1 files");
    }

    [Fact]
    public void New_presets_have_no_periodic_refresh()
    {
        using var host = new ViewModelTestHost(_testDirectory);

        host.ViewModel.Filters.InventoryRefreshMinutes.Should().Be(0);
        new ScanOptions().InventoryRefreshMinutes.Should().Be(0);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private ViewModelTestHost CreateHostAfterStartupRefresh()
    {
        var host = new ViewModelTestHost(_testDirectory);
        SpinWait.SpinUntil(() => host.Inventory.RefreshedRoots.Count == 1, WaitLimit).Should().BeTrue("the startup refresh runs once");
        // The walk has returned; its result is published on the UI thread (until then a refresh is still running).
        host.RunPostedCallbacksUntil(() => !host.ViewModel.Inventory.IsRefreshing);
        host.Inventory.LoadedRoots.Should().ContainSingle();
        return host;
    }

    private static void AssertNoFurtherDiskAccess(ViewModelTestHost host)
    {
        // Refreshes run on worker threads: give a wrongly started one time to show up.
        Thread.Sleep(300);
        host.Inventory.RefreshedRoots.Should().ContainSingle("only the startup refresh walked the disk");
        host.Inventory.LoadedRoots.Should().ContainSingle("the cache was read once, at startup");
    }

    private sealed class GatedInventoryStore : ViewModelTestHost.StubInventoryStore
    {
        private readonly ManualResetEventSlim _gate;

        public GatedInventoryStore(FileInventorySnapshot snapshot, ManualResetEventSlim gate)
            : base(snapshot)
        {
            _gate = gate;
        }

        public override FileInventorySnapshot? Load(string rootPath)
        {
            _gate.Wait(WaitLimit);
            return base.Load(rootPath);
        }
    }
}
