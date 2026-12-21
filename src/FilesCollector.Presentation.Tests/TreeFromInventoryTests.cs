using System.Collections.Specialized;
using System.Diagnostics;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Tests;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// Step 20: the tree is read from the inventory (one source for the tree, the search and the
/// plan), opens large folders at once, and keeps its expanded folders and selection through
/// every update — F5, another preset, other .gitignore rules, a new inventory.
/// </summary>
public sealed class TreeFromInventoryTests : IDisposable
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
    public void The_tree_shows_the_folders_and_files_of_the_inventory_not_of_the_disk()
    {
        SwitchableStore? store = null;
        using var host = CreateHost(root => store = new SwitchableStore(Snapshot(
            root,
            ["src/Program.cs", "virtual/OnlyInInventory.cs", "README.md", "a.txt", "deep/er/file.cs"],
            [
                new DirectoryInventoryEntry(".git", false, false, true, null, false, IsTraversed: false),
                new DirectoryInventoryEntry("denied", false, false, false, "Access to the path is denied.", false, false),
                new DirectoryInventoryEntry("empty", false, false, true, null, false, true),
                new DirectoryInventoryEntry("link", false, false, true, null, IsReparsePoint: true, false),
                new DirectoryInventoryEntry("src", false, false, true, null, false, true),
                new DirectoryInventoryEntry("virtual", false, false, true, null, false, true),
                new DirectoryInventoryEntry("virtual/.git", false, false, true, null, false, IsTraversed: false),
                new DirectoryInventoryEntry("virtual/empty inside", false, false, true, null, false, true),
            ])));
        File.WriteAllText(Path.Combine(host.ProjectRoot, "disk-only.txt"), "not in the inventory");
        host.ViewModel.Filters.RemoveGitIgnoreCommand.Execute(null);
        host.WaitForPlan();
        var root = host.ViewModel.Tree.RootNodes.Single();

        root.IsExpanded.Should().BeTrue("the root opens expanded");
        root.Children.Select(node => node.DisplayName).Should().Equal(".git", "deep", "denied", "empty", "link", "src", "virtual", "a.txt", "README.md");
        Node(root, ".git").Should().Match<FileTreeNode>(node => !node.IsTraversed && node.Children.Count == 0, "version control is not walked, so it has no expander");
        Node(root, ".git").ToolTipText.Should().Contain("Version-control metadata");
        Node(root, "denied").Should().Match<FileTreeNode>(node => !node.IsAccessible && node.StatusText == "Unavailable" && node.Children.Count == 0);
        Node(root, "denied").ToolTipText.Should().Contain("Access to the path is denied.");
        Node(root, "empty").Children.Should().BeEmpty("an empty folder has no expander");
        Node(root, "link").Should().Match<FileTreeNode>(node => node.IsReparsePoint && node.Children.Count == 0);
        Node(root, "deep").Children.Should().ContainSingle().Which.IsPlaceholder.Should().BeTrue("a folder known only from its files is an ordinary folder");
        var virtualFolder = Node(root, "virtual");
        virtualFolder.IsExpanded = true;
        virtualFolder.Children.Select(node => node.DisplayName).Should().Equal(".git", "empty inside", "OnlyInInventory.cs");
        Node(virtualFolder, "OnlyInInventory.cs").FullPath.Should().Be(Path.Combine(host.ProjectRoot, "virtual", "OnlyInInventory.cs"));
        Node(virtualFolder, "empty inside").Children.Should().BeEmpty("a folder opened from the inventory gives its empty subfolders no expander either");
        Node(virtualFolder, ".git").Children.Should().BeEmpty();
        store!.RefreshedRoots.Should().ContainSingle("expanding reads the inventory, not the disk");
    }

    [Fact]
    public void Until_the_inventory_is_ready_the_root_says_so_and_then_fills_from_the_cache()
    {
        using var loadGate = new ManualResetEventSlim();
        using var refreshGate = new ManualResetEventSlim();
        using var host = new ViewModelTestHost(
            _testDirectory,
            root => new SwitchableStore(ViewModelTestHost.CreateProjectSnapshot(root)) { LoadGate = loadGate, RefreshGate = refreshGate },
            waitForInventoryCache: false);
        try
        {
            var root = host.ViewModel.Tree.RootNodes.Single();

            root.Children.Should().ContainSingle().Which.Should().Match<FileTreeNode>(node => node.IsPlaceholder && node.IsVisible && node.DisplayName == TreeViewModel.ReadingInventoryText);

            // The cache is in; the walk that follows it is still held.
            loadGate.Set();
            host.RunPostedCallbacksUntil(() => root.Children.Any(node => node.DisplayName == "src"));

            root.IsExpanded.Should().BeTrue();
            root.Children.Select(node => node.DisplayName).Should().Equal("src");
            host.ViewModel.Tree.RootNodes.Single().Should().BeSameAs(root);
            host.ViewModel.Inventory.IsRefreshing.Should().BeTrue("the tree did not wait for the walk");
        }
        finally
        {
            refreshGate.Set();
        }
    }

    [Fact]
    public void A_new_inventory_keeps_expanded_folders_and_the_selection()
    {
        SwitchableStore? store = null;
        using var host = CreateHost(root => store = new SwitchableStore(Snapshot(root, ["src/Program.cs", "src/Old.cs", "docs/readme.md"])));
        var tree = host.ViewModel.Tree;
        var root = tree.RootNodes.Single();
        var source = Node(root, "src");
        source.IsExpanded = true;
        var program = Node(source, "Program.cs");
        tree.SelectedNode = program;
        var changes = Record(source.Children);

        // The watcher's way: the entries that did not change are the same objects.
        var previous = store!.Current;
        Publish(host, store, With(previous, add: ["src/New.cs", "fresh/inner/x.txt"], remove: ["src/Old.cs"], directories: [new DirectoryInventoryEntry("blank", false, false, true, null, false, true)]));

        tree.RootNodes.Single().Should().BeSameAs(root);
        Node(root, "src").Should().BeSameAs(source);
        source.IsExpanded.Should().BeTrue();
        source.Children.Select(node => node.DisplayName).Should().Equal("New.cs", "Program.cs");
        Node(source, "Program.cs").Should().BeSameAs(program);
        tree.SelectedNode.Should().BeSameAs(program);
        program.IsSelected.Should().BeTrue();
        changes.Should().Equal([NotifyCollectionChangedAction.Remove, NotifyCollectionChangedAction.Add], "a small change touches only the rows that changed");
        Node(root, "fresh").Children.Should().ContainSingle().Which.IsPlaceholder.Should().BeTrue("a new folder can be expanded");
        Node(root, "blank").Children.Should().BeEmpty();
        Node(root, "docs").IsExpanded.Should().BeFalse();
    }

    [Fact]
    public void The_selection_follows_a_replaced_item_and_is_cleared_when_the_item_is_gone()
    {
        SwitchableStore? store = null;
        using var host = CreateHost(root => store = new SwitchableStore(Snapshot(root, ["src/Program.cs", "src/Other.cs"])));
        var tree = host.ViewModel.Tree;
        var source = Node(tree.RootNodes.Single(), "src");
        source.IsExpanded = true;
        tree.SelectedNode = Node(source, "Program.cs");

        // The file became unreadable: another node shows it, and it stays selected.
        var unreadable = store!.Current.Files.Select(file => file.RelativePath == "src/Program.cs" ? file with { IsAccessible = false, AccessError = "Locked." } : file).ToList();
        Publish(host, store, Snapshot(store.Current.RootPath, unreadable, store.Current.Directories));

        var replacement = Node(source, "Program.cs");
        replacement.IsAccessible.Should().BeFalse();
        tree.SelectedNode.Should().BeSameAs(replacement);
        replacement.IsSelected.Should().BeTrue();
        replacement.IconGlyph.Should().Be(FileTreeNode.LockGlyph);

        Publish(host, store, With(store.Current, remove: ["src/Program.cs"]));

        tree.SelectedNode.Should().BeNull("the selected file is gone");
        source.Children.Select(node => node.DisplayName).Should().Equal("Other.cs");
    }

    [Fact]
    public void Another_preset_with_the_same_root_keeps_the_tree_and_shows_its_rules()
    {
        using var host = CreateHost(root => new SwitchableStore(Snapshot(root, ["src/Program.cs", "src/app/Service.cs"])));
        var tree = host.ViewModel.Tree;
        var root = tree.RootNodes.Single();
        var source = Node(root, "src");
        source.IsExpanded = true;
        var app = Node(source, "app");
        app.IsExpanded = true;
        var service = Node(app, "Service.cs");
        tree.SelectedNode = service;
        var other = new Preset { Id = Guid.NewGuid(), Name = "Other", ScanRootPath = host.ProjectRoot };
        other.PathRules.Add(new PathRule("src/app", PathRuleKind.Directory, CollectionMode.Excluded));
        host.PresetRepository.Save(other);

        host.ViewModel.Presets.SelectedId = other.Id;
        host.WaitForPlan();

        tree.RootNodes.Single().Should().BeSameAs(root);
        source.IsExpanded.Should().BeTrue();
        app.IsExpanded.Should().BeTrue("switching the preset does not collapse the tree");
        Node(app, "Service.cs").Should().BeSameAs(service);
        tree.SelectedNode.Should().BeSameAs(service);
        app.RuleSource.Should().Be(RuleSource.Local);
        service.EffectiveMode.Should().Be(CollectionMode.Excluded);
    }

    [Fact]
    public void Other_gitignore_rules_show_and_hide_files_without_collapsing_the_tree()
    {
        using var host = CreateHost(root =>
        {
            File.WriteAllText(Path.Combine(root, ".gitignore"), "*.log\n");
            File.WriteAllText(Path.Combine(root, "src", "debug.log"), "log\n");
            return new SwitchableStore(Snapshot(root, [".gitignore", "src/Program.cs", "src/debug.log"]));
        });
        var tree = host.ViewModel.Tree;
        var source = Node(tree.RootNodes.Single(), "src");
        source.IsExpanded = true;
        var program = Node(source, "Program.cs");
        source.Children.Select(node => node.DisplayName).Should().Equal("Program.cs");

        host.ViewModel.Filters.RemoveGitIgnoreCommand.Execute(null);
        host.WaitForPlan();

        source.IsExpanded.Should().BeTrue();
        source.Children.Select(node => node.DisplayName).Should().Equal("debug.log", "Program.cs");
        Node(source, "Program.cs").Should().BeSameAs(program);

        host.ViewModel.Filters.RestoreAutoGitIgnoreCommand.Execute(null);
        host.WaitForPlan();

        source.Children.Select(node => node.DisplayName).Should().Equal("Program.cs");
        Node(source, "Program.cs").Should().BeSameAs(program);
    }

    [Fact]
    public void A_folder_of_ten_thousand_files_opens_at_once_and_a_change_in_it_touches_one_row()
    {
        const int FileCount = 10_000;
        const int FolderCount = 100;
        SwitchableStore? store = null;
        using var host = CreateHost(root => store = new SwitchableStore(Snapshot(
            root,
            ["src/Program.cs", .. Enumerable.Range(0, FileCount).Select(index => $"big/File{index:D5}.cs"), .. Enumerable.Range(0, FolderCount).Select(index => $"big/Folder{index:D3}/inner.txt")])));
        var big = Node(host.ViewModel.Tree.RootNodes.Single(), "big");

        var stopwatch = Stopwatch.StartNew();
        big.IsExpanded = true;
        stopwatch.Stop();

        big.Children.Should().HaveCount(FileCount + FolderCount);
        big.Children.Take(FolderCount).Should().OnlyContain(node => node.IsDirectory, "folders come first");
        stopwatch.Elapsed.Should().BeLessThan(TimeBudget.Of(TimeSpan.FromSeconds(1)), "the children come from memory (here {0} ms)", stopwatch.ElapsedMilliseconds);

        var changes = Record(big.Children);
        stopwatch.Restart();
        Publish(host, store!, With(store!.Current, add: ["big/File05000a.cs"]));
        var updateTime = stopwatch.Elapsed;

        changes.Should().Equal([NotifyCollectionChangedAction.Add], "one new file is one new row");
        big.Children.Should().HaveCount(FileCount + FolderCount + 1);
        Node(big, "File05000a.cs").Should().BeSameAs(big.Children[FolderCount + 5001]);
        updateTime.Should().BeLessThan(TimeBudget.Of(TimeSpan.FromSeconds(2)));

        // A full walk makes new entry objects: the rows stay all the same.
        changes.Clear();
        Publish(host, store, Snapshot(store.Current.RootPath, store.Current.Files.Select(file => file with { }).ToList(), store.Current.Directories));
        changes.Should().BeEmpty("nothing the tree shows changed");

        // Many changes at once replace the rows in one update.
        Publish(host, store, With(store.Current, add: [.. Enumerable.Range(0, 100).Select(index => $"big/Added{index}.txt")]));
        changes.Should().Equal([NotifyCollectionChangedAction.Reset]);
        big.Children.Should().HaveCount(FileCount + FolderCount + 101);
        big.IsExpanded.Should().BeTrue();
    }

    [Fact]
    public void The_context_menu_acts_on_the_item_under_the_mouse_and_does_not_open_over_empty_space()
    {
        using var host = CreateHost(root => new SwitchableStore(Snapshot(root, ["src/Program.cs", "docs/readme.md"])));
        var tree = host.ViewModel.Tree;
        var root = tree.RootNodes.Single();
        var source = Node(root, "src");
        source.IsExpanded = true;
        var program = Node(source, "Program.cs");
        tree.SelectedNode = program;

        // A right click on empty space: no menu, so the selected file keeps its rule.
        tree.PrepareContextMenu(null).Should().BeFalse();
        tree.ContextMenuTarget.Should().BeNull();
        tree.ApplyContextModeCommand.CanExecute(CollectionMode.Excluded).Should().BeFalse();
        tree.ApplyContextModeCommand.Execute(CollectionMode.Excluded);
        program.HasLocalRule.Should().BeFalse();
        tree.PrepareContextMenu(FileTreeNode.CreatePlaceholder()).Should().BeFalse("a placeholder is no item");

        // A right click on a folder: the rule goes to the folder.
        var docs = Node(root, "docs");
        tree.PrepareContextMenu(docs).Should().BeTrue();
        tree.ApplyContextModeCommand.Execute(CollectionMode.Listed);
        host.WaitForPlan();

        docs.RuleSource.Should().Be(RuleSource.Local);
        docs.RuleMode.Should().Be(CollectionMode.Listed);
        program.HasLocalRule.Should().BeFalse();
        tree.ResetContextRuleCommand.CanExecute(null).Should().BeTrue();
        tree.ResetContextRuleCommand.Execute(null);
        docs.HasLocalRule.Should().BeFalse();
        host.ViewModel.Presets.IsDirty.Should().BeFalse("the rule was set and removed again");
    }

    [Fact]
    public void Icons_tell_folders_open_folders_files_links_and_unavailable_items_apart()
    {
        using var host = CreateHost(root => new SwitchableStore(Snapshot(
            root,
            [
                new FileInventoryEntry(Path.Combine(root, "src", "Program.cs"), "src/Program.cs", ".cs", 18, false, false, true, null),
                new FileInventoryEntry(Path.Combine(root, "linked.txt"), "linked.txt", ".txt", 1, false, false, true, null, IsReparsePoint: true),
                new FileInventoryEntry(Path.Combine(root, "locked.bin"), "locked.bin", ".bin", null, false, false, false, "Locked."),
            ],
            [
                new DirectoryInventoryEntry("link", false, false, true, null, true, false),
                new DirectoryInventoryEntry("src", false, false, true, null, false, true),
            ])));
        var root = host.ViewModel.Tree.RootNodes.Single();
        var source = Node(root, "src");

        root.IconGlyph.Should().Be(FileTreeNode.FolderOpenGlyph);
        source.IconGlyph.Should().Be(FileTreeNode.FolderGlyph);
        source.IsExpanded = true;
        source.IconGlyph.Should().Be(FileTreeNode.FolderOpenGlyph);
        Node(source, "Program.cs").IconGlyph.Should().Be(FileTreeNode.DocumentGlyph);
        Node(root, "link").IconGlyph.Should().Be(FileTreeNode.LinkGlyph);
        Node(root, "linked.txt").IconGlyph.Should().Be(FileTreeNode.LinkGlyph);
        Node(root, "locked.bin").IconGlyph.Should().Be(FileTreeNode.LockGlyph);
        FileTreeNode.CreatePlaceholder().IconGlyph.Should().BeEmpty();
    }

    private ViewModelTestHost CreateHost(Func<string, ViewModelTestHost.StubInventoryStore> store)
    {
        var host = new ViewModelTestHost(_testDirectory, store);
        SpinWait.SpinUntil(() => host.Inventory.RefreshedRoots.Count == 1, WaitLimit).Should().BeTrue("the startup refresh runs once");
        host.RunPostedCallbacksUntil(() => !host.ViewModel.Inventory.IsRefreshing && host.ViewModel.Inventory.Tree is not null);
        host.WaitForPlan();
        return host;
    }

    /// <summary>Makes <paramref name="next"/> the inventory, as a walk does, and waits until the window shows it.</summary>
    private static void Publish(ViewModelTestHost host, SwitchableStore store, FileInventorySnapshot next)
    {
        // F5 during a walk starts no second one: let a walk still running finish first.
        host.RunPostedCallbacksUntil(() => !host.ViewModel.Inventory.IsRefreshing);
        store.Current = next;
        host.ViewModel.RefreshCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => ReferenceEquals(host.ViewModel.Inventory.Snapshot, next));
        host.WaitForPlan();
    }

    private static FileTreeNode Node(FileTreeNode parent, string name)
    {
        return parent.Children.Single(node => node.DisplayName == name);
    }

    private static List<NotifyCollectionChangedAction> Record(INotifyCollectionChanged collection)
    {
        var actions = new List<NotifyCollectionChangedAction>();
        collection.CollectionChanged += (_, e) => actions.Add(e.Action);
        return actions;
    }

    private static FileInventorySnapshot Snapshot(string root, IReadOnlyList<string> files, IReadOnlyList<DirectoryInventoryEntry>? directories = null)
    {
        return Snapshot(root, files.Select(path => Entry(root, path)).ToList(), directories);
    }

    private static FileInventorySnapshot Snapshot(string root, IReadOnlyList<FileInventoryEntry> files, IReadOnlyList<DirectoryInventoryEntry>? directories = null)
    {
        var snapshot = new FileInventorySnapshot
        {
            RootPath = root,
            CreatedAt = DateTimeOffset.Now,
            Files = [.. files],
            Directories = [.. directories ?? []],
            ExtensionCounts = files.GroupBy(file => file.Extension, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase)
        };
        snapshot.SortByPath();
        return snapshot;
    }

    /// <summary>The snapshot with files added and removed; the other entries stay the same objects, as after an update of the inventory.</summary>
    private static FileInventorySnapshot With(FileInventorySnapshot snapshot, string[]? add = null, string[]? remove = null, DirectoryInventoryEntry[]? directories = null)
    {
        var removed = new HashSet<string>(remove ?? [], StringComparer.Ordinal);
        var files = snapshot.Files.Where(file => !removed.Contains(file.RelativePath)).Concat((add ?? []).Select(path => Entry(snapshot.RootPath, path))).ToList();
        return Snapshot(snapshot.RootPath, files, [.. snapshot.Directories, .. directories ?? []]);
    }

    private static FileInventoryEntry Entry(string root, string relativePath)
    {
        return new FileInventoryEntry(
            Path.Join(root, relativePath.Replace('/', Path.DirectorySeparatorChar)),
            relativePath,
            Path.GetExtension(relativePath),
            relativePath.Length,
            false,
            false,
            true,
            null);
    }

    /// <summary>Returns <see cref="Current"/> from Load and Refresh; Load can wait for a gate.</summary>
    private sealed class SwitchableStore(FileInventorySnapshot snapshot) : ViewModelTestHost.StubInventoryStore(snapshot)
    {
        public FileInventorySnapshot Current { get; set; } = snapshot;

        public ManualResetEventSlim? LoadGate { get; init; }

        public ManualResetEventSlim? RefreshGate { get; init; }

        public override FileInventorySnapshot? Load(string rootPath)
        {
            LoadGate?.Wait(WaitLimit);
            LoadedRoots.Enqueue(rootPath);
            return IsCurrent(rootPath) ? Current : null;
        }

        public override FileInventorySnapshot Refresh(string rootPath, IReadOnlyCollection<string>? excludedDirectories, bool followReparsePoints, IProgress<InventoryRefreshProgress>? progress, CancellationToken cancellationToken)
        {
            RefreshGate?.Wait(WaitLimit, cancellationToken);
            RefreshedRoots.Enqueue(rootPath);
            RefreshFollowArguments.Enqueue(followReparsePoints);
            return IsCurrent(rootPath) ? Current : new FileInventorySnapshot { RootPath = rootPath };
        }

        private bool IsCurrent(string rootPath) => string.Equals(rootPath, Current.RootPath, StringComparison.OrdinalIgnoreCase);
    }
}
