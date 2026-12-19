using FilesCollector.Core.Inventory;
using FilesCollector.Core.Rules;
using FilesCollector.Infrastructure.Settings;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// The search of the "File tree" tab: the flat list of matching files (and folders) instead
/// of the tree, its options, sorting, and rules set on several rows at once.
/// </summary>
public sealed class SearchTests : IDisposable
{
    /// <summary>The project of every test, besides <c>src/Program.cs</c> of the host; the sizes are the lengths.</summary>
    private static readonly string[] ProjectFiles =
    [
        "src/App/MainWindow.xaml.cs",
        "src/App/Views/Main.xaml",
        "src/App/README.md",
        "docs/README.md",
        "docs/guide.md",
        "tests/ProgramTests.cs",
        "src.txt"
    ];

    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Typing_shows_the_matching_files_instead_of_the_tree_after_a_pause()
    {
        using var host = CreateHost();
        var search = host.ViewModel.Search;
        // As in the program (the other tests search without the pause).
        search.Delay = SearchViewModel.DefaultDelay;
        search.IsTreeVisible.Should().BeTrue();

        search.Text = "readme";

        search.IsActive.Should().BeFalse("the search waits until the typing stops");
        host.RunPostedCallbacksUntil(() => search.IsActive);
        search.IsTreeVisible.Should().BeFalse();
        Paths(search).Should().Equal("docs/README.md", "src/App/README.md");
        search.Summary.Should().Be("Found: 2");
        search.HasEmptyMessage.Should().BeFalse();
    }

    [Theory]
    [InlineData("App/Views", "src/App/Views/Main.xaml")]
    [InlineData(@"App\Views", "src/App/Views/Main.xaml")]
    [InlineData("  main.XAML ", "src/App/Views/Main.xaml")]
    [InlineData("program", "src/Program.cs", "tests/ProgramTests.cs")]
    public void The_path_or_the_name_may_contain_the_text_with_either_slash(string text, params string[] expected)
    {
        using var host = CreateHost();

        Search(host, text);

        Paths(host.ViewModel.Search).Should().Equal(expected);
    }

    [Fact]
    public void A_full_path_inside_the_scan_root_finds_its_file()
    {
        using var host = CreateHost();

        Search(host, Path.Combine(host.ProjectRoot, "docs", "guide.md"));

        Paths(host.ViewModel.Search).Should().Equal("docs/guide.md");
    }

    [Fact]
    public void Clearing_the_search_brings_back_the_tree_with_its_expanded_folders()
    {
        using var host = CreateHost();
        var tree = host.ViewModel.Tree;
        var root = tree.RootNodes.Should().ContainSingle().Which;
        var src = root.Children.Single(node => node.DisplayName == "src");
        tree.LoadChildren(src);
        var children = src.Children.ToList();

        Search(host, "readme");
        host.ViewModel.Search.ClearCommand.Execute(null);

        host.ViewModel.Search.IsActive.Should().BeFalse("clearing does not wait");
        host.ViewModel.Search.IsTreeVisible.Should().BeTrue();
        host.ViewModel.Search.Results.Should().BeEmpty();
        host.ViewModel.Search.Summary.Should().BeEmpty();
        tree.RootNodes.Should().ContainSingle().Which.Should().BeSameAs(root, "the tree is not loaded again");
        src.AreChildrenLoaded.Should().BeTrue();
        src.Children.Should().Equal(children);
        src.Children.Should().OnlyContain(node => node.IsVisible, "the search no longer filters the tree");
    }

    [Fact]
    public void Match_case_is_applied_at_once_and_remembered()
    {
        using var host = CreateHost();
        Search(host, "README");
        Paths(host.ViewModel.Search).Should().HaveCount(2);

        host.ViewModel.Settings.SearchMatchCase = true;
        Search(host, "readme");

        Paths(host.ViewModel.Search).Should().BeEmpty();
        host.ViewModel.Search.EmptyMessage.Should().Be("Nothing found.");
        host.ViewModel.Search.Summary.Should().Be("Found: 0");
        new JsonAppSessionStore(host.AppPaths).LoadSettings().SearchMatchCase.Should().BeTrue();

        host.ViewModel.Settings.SearchMatchCase = false;

        Paths(host.ViewModel.Search).Should().HaveCount(2, "turning the option off searches again");
    }

    [Fact]
    public void Folders_are_listed_on_request_in_tree_order_with_the_size_of_their_files()
    {
        using var host = CreateHost();
        host.ViewModel.Settings.SearchIncludeFolders = true;

        Search(host, "src");

        var search = host.ViewModel.Search;
        Paths(search).Should().Equal(
            "src",
            "src/App",
            "src/App/MainWindow.xaml.cs",
            "src/App/README.md",
            "src/App/Views",
            "src/App/Views/Main.xaml",
            "src/Program.cs",
            "src.txt");
        var folder = search.Results[1];
        folder.IsDirectory.Should().BeTrue();
        folder.DisplayName.Should().Be("App/");
        folder.SizeBytes.Should().Be(ProjectFiles.Where(path => path.StartsWith("src/App/", StringComparison.Ordinal)).Sum(path => (long)path.Length));
        folder.FullPath.Should().Be(Path.Combine(host.ProjectRoot, "src", "App"));
        search.Summary.Should().Be("Found: 8 (5 files, 3 folders)");
        new JsonAppSessionStore(host.AppPaths).LoadSettings().SearchIncludeFolders.Should().BeTrue();

        host.ViewModel.Settings.SearchIncludeFolders = false;

        search.Results.Should().OnlyContain(row => !row.IsDirectory, "the option applies at once");
        search.Summary.Should().Be("Found: 5");
    }

    [Fact]
    public void Full_paths_are_shown_on_request()
    {
        using var host = CreateHost();
        Search(host, "guide");
        var row = host.ViewModel.Search.Results.Should().ContainSingle().Which;
        row.DisplayPath.Should().Be("docs/guide.md");
        var changed = new List<string?>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        host.ViewModel.Settings.SearchShowAbsolutePaths = true;

        row.DisplayPath.Should().Be(Path.Combine(host.ProjectRoot, "docs", "guide.md"));
        changed.Should().Contain(string.Empty, "a shown row reads its values again");
        new JsonAppSessionStore(host.AppPaths).LoadSettings().SearchShowAbsolutePaths.Should().BeTrue();
    }

    [Fact]
    public void Rows_show_the_mode_and_its_source_or_the_filter_that_decided()
    {
        using var host = CreateHost(extraEntries: root => [Entry(root, "src/.env", "SECRET=1\n", isHidden: true)]);

        Search(host, "src");

        var rows = host.ViewModel.Search.Results.ToDictionary(row => row.RelativePath);
        rows["src/Program.cs"].ModeText.Should().Be("Full");
        rows["src/Program.cs"].SourceText.Should().Be("Global");
        rows["src/.env"].EffectiveMode.Should().Be(CollectionMode.Excluded);
        rows["src/.env"].IsDecidedByFilter.Should().BeTrue();
        rows["src/.env"].SourceText.Should().Be("Filter: hidden_file");
        rows["src/.env"].ToolTipText.Should().Contain("Excluded:");
        rows["src/Program.cs"].SizeText.Should().Be("18 B");
    }

    [Fact]
    public void Sorting_by_a_column_and_again_reverses_it()
    {
        using var host = CreateHost();
        var search = host.ViewModel.Search;
        Search(host, "s");
        search.SortColumn.Should().Be(SearchSortColumn.Path);

        search.SortBy(SearchSortColumn.Name);
        search.Results.Select(row => row.Name).Should().BeInAscendingOrder(StringComparer.OrdinalIgnoreCase);

        search.SortBy(SearchSortColumn.Name);
        search.SortDescending.Should().BeTrue();
        search.Results.Select(row => row.Name).Should().BeInDescendingOrder(StringComparer.OrdinalIgnoreCase);

        search.SortBy(SearchSortColumn.Size);
        search.SortDescending.Should().BeFalse("another column starts ascending");
        search.Results.Select(row => row.SizeBytes).Should().BeInAscendingOrder();

        search.SortBy(SearchSortColumn.Path);
        search.SortBy(SearchSortColumn.Path);
        Paths(search).Should().Equal(Paths(search).OrderByDescending(path => path, Comparer<string>.Create(FileSearchIndex.TreeOrder.ComparePaths)));

        Search(host, "md");
        search.SortDescending.Should().BeTrue("a new search keeps the sort");
        Paths(search).Should().Equal("src/App/README.md", "docs/README.md", "docs/guide.md");
    }

    [Fact]
    public void Sorting_by_mode_puts_the_rows_in_mode_order()
    {
        using var host = CreateHost();
        var search = host.ViewModel.Search;
        Search(host, "md");
        Select(host, "docs/guide.md");
        search.ApplyModeCommand.Execute(CollectionMode.Excluded);
        host.WaitForPlan();

        search.SortBy(SearchSortColumn.Mode);

        search.Results.Select(row => row.EffectiveMode).Should().BeInAscendingOrder();
        search.Results.Last().RelativePath.Should().Be("docs/guide.md");

        // A rule change does not move the rows under the mouse; sorting again does.
        var order = Paths(search);
        Select(host, order[0]);
        search.ApplyModeCommand.Execute(CollectionMode.Excluded);
        host.WaitForPlan();
        Paths(search).Should().Equal(order);
        search.Results[0].EffectiveMode.Should().Be(CollectionMode.Excluded);
        search.SortBy(SearchSortColumn.Mode);
        search.SortBy(SearchSortColumn.Mode);
        search.Results.Select(row => row.EffectiveMode).Should().BeInAscendingOrder();
        Paths(search)[0].Should().NotBe(order[0]);
    }

    [Fact]
    public void A_rule_is_set_on_every_selected_row_and_the_list_keeps_its_order_and_selection()
    {
        using var host = CreateHost();
        var search = host.ViewModel.Search;
        Search(host, "md");
        var rows = search.Results.ToList();
        Select(host, "docs/README.md", "src/App/README.md");
        search.ApplyModeCommand.CanExecute(CollectionMode.Listed).Should().BeTrue();

        using var canExecuteChanges = new CanExecuteCounter(search.ResetRulesCommand);
        search.ApplyModeCommand.Execute(CollectionMode.Listed);

        canExecuteChanges.Count.Should().BeGreaterThan(0, "the selected rows have a rule of their own now: Reset is enabled");
        var readme = search.Results.Single(row => row.RelativePath == "docs/README.md");
        readme.SourceText.Should().Be("Local", "the rule shows at once");
        readme.EffectiveMode.Should().Be(CollectionMode.Full, "the mode in the report is the plan's, calculated in a moment");
        host.ViewModel.Tree.RuleCount.Should().Be(2);
        host.ViewModel.Presets.IsDirty.Should().BeTrue("rules are part of the preset");
        host.ViewModel.StatusText.Should().Be("Rule applied to 2 items → Listed");
        host.WaitForPlan();
        search.Results.Should().Equal(rows, "the rows stay where they were");
        search.SelectedItems.Select(row => row.RelativePath).Should().Equal("docs/README.md", "src/App/README.md");
        search.Results.Where(row => row.Name == "README.md").Should().OnlyContain(row => row.EffectiveMode == CollectionMode.Listed && row.SourceText == "Local");
        host.PlanService.TryGetItem("docs/README.md", out var planned).Should().BeTrue();
        planned!.Mode.Should().Be(CollectionMode.Listed, "the plan follows the rules");
        host.ViewModel.Tree.SelectedMode.Should().Be(CollectionMode.Listed);
    }

    [Fact]
    public void A_folder_rule_set_with_rows_inside_it_keeps_the_rules_of_those_rows()
    {
        using var host = CreateHost();
        var search = host.ViewModel.Search;
        host.ViewModel.Settings.SearchIncludeFolders = true;
        Search(host, "src/App");
        Select(host, "src/App/README.md");
        search.ApplyModeCommand.Execute(CollectionMode.Signatures);
        Select(host, "src/App/Views/Main.xaml");
        search.ApplyModeCommand.Execute(CollectionMode.Listed);

        // The folder and a file inside it, together: the folder rule replaces the rules inside it,
        // but not the rule of the selected file.
        Select(host, "src/App/README.md", "src/App");
        search.ApplyModeCommand.Execute(CollectionMode.Excluded);
        host.WaitForPlan();

        var rules = host.ViewModel.Tree.RuleCount;
        rules.Should().Be(2, "src/App (folder) and src/App/README.md; the rule of Main.xaml was replaced");
        var main = search.Results.Single(row => row.RelativePath == "src/App/Views/Main.xaml");
        main.EffectiveMode.Should().Be(CollectionMode.Excluded);
        main.SourceText.Should().Be("Inherited");
        search.Results.Single(row => row.RelativePath == "src/App/README.md").SourceText.Should().Be("Local");
        host.ViewModel.StatusText.Should().Be("Rule applied to 2 items → Excluded");
    }

    [Fact]
    public void Reset_removes_the_rules_of_the_selected_rows_only()
    {
        using var host = CreateHost();
        var search = host.ViewModel.Search;
        Search(host, "md");
        Select(host, "docs/README.md", "docs/guide.md", "src/App/README.md");
        search.ApplyModeCommand.Execute(CollectionMode.Excluded);

        Select(host, "docs/README.md", "docs/guide.md");
        search.ResetRulesCommand.CanExecute(null).Should().BeTrue();
        search.ResetRulesCommand.Execute(null);

        host.ViewModel.Tree.RuleCount.Should().Be(1);
        host.ViewModel.StatusText.Should().Be("Local rules reset on 2 items.");
        search.ResetRulesCommand.CanExecute(null).Should().BeFalse("the selected rows have no rule of their own now");
        host.WaitForPlan();
        search.Results.Single(row => row.RelativePath == "src/App/README.md").EffectiveMode.Should().Be(CollectionMode.Excluded);
        search.Results.Single(row => row.RelativePath == "docs/guide.md").EffectiveMode.Should().Be(CollectionMode.Full);

        host.ViewModel.Tree.SelectedMode = CollectionMode.Full;
        Select(host, "src/App/README.md");
        host.ViewModel.Tree.SelectedMode.Should().Be(CollectionMode.Excluded, "the rule panel starts from the rule of the selected row");
        search.ResetRulesCommand.Execute(null);
        host.ViewModel.StatusText.Should().Be("Local rule reset: README.md");
    }

    [Fact]
    public void The_rule_panel_acts_on_the_selection_and_starts_from_the_rule_of_a_single_row()
    {
        using var host = CreateHost();
        var search = host.ViewModel.Search;
        Search(host, "guide");
        search.ApplySelectedModeCommand.CanExecute(null).Should().BeFalse("nothing is selected");

        Select(host, "docs/guide.md");
        host.ViewModel.StatusText.Should().Be(Path.Combine(host.ProjectRoot, "docs", "guide.md"));
        host.ViewModel.Tree.SelectedMode = CollectionMode.Signatures;
        search.ApplySelectedModeCommand.Execute(null);

        host.ViewModel.StatusText.Should().Be("File rule applied: guide.md → Signatures");
        search.Results.Single().RuleMode.Should().Be(CollectionMode.Signatures);
    }

    [Fact]
    public void The_paths_of_the_selected_rows_are_copied_as_shown_in_tree_order()
    {
        using var host = CreateHost();
        var search = host.ViewModel.Search;
        Search(host, "md");
        Select(host, "src/App/README.md", "docs/guide.md");

        search.CopyPathsCommand.Execute(null);

        host.Clipboard.Text.Should().Be($"docs/guide.md{Environment.NewLine}src/App/README.md");
        host.ViewModel.StatusText.Should().Be("2 paths copied.");

        host.Clipboard.IsAvailable = false;
        search.CopyPathsCommand.Execute(null);
        host.ViewModel.StatusText.Should().Be("The clipboard is used by another program. Try again.");
    }

    [Fact]
    public void The_summary_counts_the_selection()
    {
        using var host = CreateHost();
        Search(host, "md");

        Select(host, "docs/README.md", "docs/guide.md");

        host.ViewModel.Search.Summary.Should().Be("Found: 3 · 2 selected");
    }

    [Fact]
    public void Rows_that_leave_the_list_are_no_longer_selected()
    {
        using var host = CreateHost();
        var search = host.ViewModel.Search;
        Search(host, "md");
        Select(host, "docs/guide.md");

        Search(host, "readme");

        search.SelectedItems.Should().BeEmpty();
        search.ApplyModeCommand.CanExecute(CollectionMode.Full).Should().BeFalse();
    }

    [Fact]
    public void The_same_path_is_the_same_row_from_one_search_to_the_next()
    {
        using var host = CreateHost();
        var search = host.ViewModel.Search;
        Search(host, "md");
        var guide = search.Results.Single(row => row.Name == "guide.md");

        Search(host, "guide");

        search.Results.Should().ContainSingle().Which.Should().BeSameAs(guide, "a list control keeps a selected row by its object");
    }

    [Fact]
    public void Without_an_inventory_the_list_says_when_it_appears()
    {
        using var gate = new ManualResetEventSlim();
        try
        {
            using var host = new ViewModelTestHost(_testDirectory, waitForInventoryCache: false, inventoryStore: root => new GatedInventoryStore(root, gate));
            host.ViewModel.Search.Delay = TimeSpan.Zero;

            host.ViewModel.Search.Text = "Program";

            host.ViewModel.Search.IsActive.Should().BeTrue();
            host.ViewModel.Search.Results.Should().BeEmpty();
            host.ViewModel.Search.EmptyMessage.Should().Be("The list appears when the inventory of the scan root is ready.");
            host.ViewModel.Search.Summary.Should().BeEmpty();

            // The list fills in when the plan arrives.
            gate.Set();
            host.RunPostedCallbacksUntil(() => host.ViewModel.Search.Results.Count == 1);
            host.ViewModel.Search.EmptyMessage.Should().BeEmpty();
            host.ViewModel.Search.Summary.Should().Be("Found: 1");
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public void Another_scan_root_never_shows_the_files_of_the_previous_one()
    {
        using var host = CreateHost();
        Search(host, "readme");
        host.ViewModel.Search.Results.Should().HaveCount(2);

        host.ViewModel.SetRoot(host.ApplicationDirectory);
        host.WaitForPlan();

        host.ViewModel.Search.IsActive.Should().BeTrue("the search field keeps its text");
        host.ViewModel.Search.Results.Should().BeEmpty();
        host.ViewModel.Search.EmptyMessage.Should().Be("The list appears when the inventory of the scan root is ready.");

        host.ViewModel.SetRoot(host.ProjectRoot);
        // The inventory of the root is read from its cache in the background, then the plan follows.
        host.RunPostedCallbacksUntil(() => host.ViewModel.Search.Results.Count > 0);

        Paths(host.ViewModel.Search).Should().Equal("docs/README.md", "src/App/README.md");
        host.ViewModel.Search.EmptyMessage.Should().BeEmpty();
    }

    [Fact]
    public void A_root_with_the_same_files_shows_its_own_full_paths()
    {
        var copy = Path.Combine(_testDirectory, "copy");
        using var host = CreateHost(storeFactory: snapshot => new TwoRootInventoryStore(snapshot, copy));
        host.ViewModel.Settings.SearchShowAbsolutePaths = true;
        host.ViewModel.Settings.SearchIncludeFolders = true;
        Search(host, "views");
        host.ViewModel.Search.Results.Should().OnlyContain(row => row.DisplayPath.StartsWith(host.ProjectRoot, StringComparison.Ordinal));

        host.ViewModel.SetRoot(copy);
        host.RunPostedCallbacksUntil(() => host.ViewModel.Search.Results.Count > 0);

        host.ViewModel.Search.Results.Select(row => row.DisplayPath).Should().Equal(
            Path.Combine(copy, "src", "App", "Views"),
            Path.Combine(copy, "src", "App", "Views", "Main.xaml"));
    }

    [Fact]
    public void Resetting_items_without_a_rule_of_their_own_changes_nothing()
    {
        using var host = CreateHost();
        var changes = 0;
        host.ViewModel.Tree.RulesChanged += (_, _) => changes++;

        host.ViewModel.Tree.ResetRules([new RuleTarget("docs/guide.md", false), new RuleTarget("docs", true)]).Should().Be(0);
        host.ViewModel.Tree.ApplyMode(Array.Empty<RuleTarget>(), CollectionMode.Excluded).Should().Be(0);

        changes.Should().Be(0);
        host.ViewModel.Presets.IsDirty.Should().BeFalse();
    }

    [Fact]
    public void Files_hidden_by_gitignore_are_not_listed_like_in_the_tree()
    {
        using var host = CreateHost(extraEntries: root =>
        {
            File.WriteAllText(Path.Combine(root, ".gitignore"), "*.txt\n");
            return [Entry(root, ".gitignore", "*.txt\n")];
        });
        host.ViewModel.Filters.GitIgnore.Reload();
        host.WaitForPlan();

        Search(host, "src");

        Paths(host.ViewModel.Search).Should().NotContain("src.txt");
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private ViewModelTestHost CreateHost(
        Func<string, IEnumerable<FileInventoryEntry>>? extraEntries = null,
        Func<FileInventorySnapshot, ViewModelTestHost.StubInventoryStore>? storeFactory = null)
    {
        var host = new ViewModelTestHost(_testDirectory, root =>
        {
            var snapshot = CreateSnapshot(root, extraEntries);
            return storeFactory?.Invoke(snapshot) ?? new ViewModelTestHost.StubInventoryStore(snapshot);
        });
        host.ViewModel.Search.Delay = TimeSpan.Zero;
        return host;
    }

    /// <summary>The project of the tests under <paramref name="root"/>, written to disk.</summary>
    private static FileInventorySnapshot CreateSnapshot(string root, Func<string, IEnumerable<FileInventoryEntry>>? extraEntries = null)
    {
        var entries = new List<FileInventoryEntry>();
        entries.Add(Entry(root, "src/Program.cs", "class Program { }\n"));
        entries.AddRange(ProjectFiles.Select(path => Entry(root, path, path)));
        entries.AddRange(extraEntries?.Invoke(root) ?? []);
        return new FileInventorySnapshot
        {
            RootPath = root,
            Files = entries,
            ExtensionCounts = entries.GroupBy(entry => entry.Extension, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase)
        };
    }

    /// <summary>A file on disk with this content, and its inventory entry.</summary>
    private static FileInventoryEntry Entry(string root, string relativePath, string content, bool isHidden = false)
    {
        var fullPath = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
        return new FileInventoryEntry(fullPath, relativePath, Path.GetExtension(relativePath), content.Length, isHidden, false, true, null);
    }

    private static void Search(ViewModelTestHost host, string text)
    {
        host.ViewModel.Search.Text = text;
        host.ViewModel.Search.IsActive.Should().BeTrue();
    }

    private static void Select(ViewModelTestHost host, params string[] relativePaths)
    {
        var search = host.ViewModel.Search;
        search.SetSelection(relativePaths.Select(path => search.Results.Single(row => row.RelativePath == path)).ToList());
    }

    private static List<string> Paths(SearchViewModel search)
    {
        return search.Results.Select(row => row.RelativePath).ToList();
    }

    /// <summary>The same project in two folders: the second root has the same files as the first.</summary>
    private sealed class TwoRootInventoryStore(FileInventorySnapshot first, string secondRoot) : ViewModelTestHost.StubInventoryStore(first)
    {
        private readonly FileInventorySnapshot _second = CreateSnapshot(secondRoot);

        public override FileInventorySnapshot? Load(string rootPath)
        {
            return IsSecond(rootPath) ? _second : base.Load(rootPath);
        }

        public override FileInventorySnapshot Refresh(string rootPath, IReadOnlyCollection<string>? excludedDirectories, bool followReparsePoints, IProgress<InventoryRefreshProgress>? progress, CancellationToken cancellationToken)
        {
            return IsSecond(rootPath) ? _second : base.Refresh(rootPath, excludedDirectories, followReparsePoints, progress, cancellationToken);
        }

        private bool IsSecond(string rootPath)
        {
            return string.Equals(Path.GetFullPath(rootPath), Path.GetFullPath(_second.RootPath), StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Counts the CanExecuteChanged events of a command (what a button listens to).</summary>
    private sealed class CanExecuteCounter : IDisposable
    {
        private readonly System.Windows.Input.ICommand _command;

        public CanExecuteCounter(System.Windows.Input.ICommand command)
        {
            _command = command;
            _command.CanExecuteChanged += OnChanged;
        }

        public int Count { get; private set; }

        public void Dispose()
        {
            _command.CanExecuteChanged -= OnChanged;
        }

        private void OnChanged(object? sender, EventArgs e)
        {
            Count++;
        }
    }

    /// <summary>An inventory whose cache loads only when the gate opens: until then there is no plan.</summary>
    private sealed class GatedInventoryStore(string root, ManualResetEventSlim gate) : ViewModelTestHost.StubInventoryStore(ViewModelTestHost.CreateProjectSnapshot(root))
    {
        public override FileInventorySnapshot? Load(string rootPath)
        {
            gate.Wait(TimeSpan.FromSeconds(30));
            return base.Load(rootPath);
        }
    }
}
