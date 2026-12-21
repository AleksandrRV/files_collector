using FilesCollector.Core.Ignore;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Presets;
using FilesCollector.Infrastructure.Ignore;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// The automatic .gitignore in the window: found by itself, nested files, "Remove" kept
/// after a restart, "Restore auto", a new root, an edit on disk, the report waiting for the
/// search.
/// </summary>
public sealed class GitIgnoreAutomationTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void A_folder_with_a_gitignore_picks_it_up_by_itself_with_the_nested_ones()
    {
        using var host = CreateHost();
        var viewModel = host.ViewModel;

        viewModel.Filters.GitIgnoreMode.Should().Be(GitIgnoreMode.Auto);
        viewModel.Filters.GitIgnore.StatusText.Should().Be("Using: .gitignore (+1 nested) — 3 rule(s)");
        viewModel.Filters.GitIgnore.SourcesText.Should().Contain(".gitignore — scan root, 2 rule(s)").And.Contain("src/.gitignore — folder inside the root, 1 rule(s)");
        PlanPaths(host).Should().Contain(["src/Program.cs", "src/keep.log"]).And.NotContain(["logs/a.log", "src/b.log", "build/out.txt"]);
        viewModel.Tree.RootNodes.Single().Children.Should().NotContain(node => node.DisplayName == "build");
        viewModel.Presets.IsDirty.Should().BeFalse("finding the files changes nothing in the preset");
    }

    [Fact]
    public void A_removed_gitignore_stays_removed_after_a_restart()
    {
        using (var host = CreateHost())
        {
            var viewModel = host.ViewModel;
            viewModel.Filters.RemoveGitIgnoreCommand.Execute(null);
            host.WaitForPlan();

            viewModel.Filters.GitIgnore.StatusText.Should().Be("Off: no .gitignore rules are applied.");
            viewModel.Filters.GitIgnoreModeText.Should().StartWith("Off");
            PlanPaths(host).Should().Contain(["logs/a.log", "src/b.log", "build/out.txt"]);
            viewModel.Presets.IsDirty.Should().BeTrue("the setting belongs to the preset");
            viewModel.Filters.RemoveGitIgnoreCommand.CanExecute(null).Should().BeFalse();
            viewModel.Presets.SaveCommand.Execute(null);
            viewModel.Shutdown();
        }

        using var restarted = CreateHost();
        restarted.ViewModel.Filters.GitIgnoreMode.Should().Be(GitIgnoreMode.Off);
        PlanPaths(restarted).Should().Contain("logs/a.log");

        restarted.ViewModel.Filters.RestoreAutoGitIgnoreCommand.Execute(null);
        restarted.WaitForPlan();

        restarted.ViewModel.Filters.GitIgnoreMode.Should().Be(GitIgnoreMode.Auto);
        PlanPaths(restarted).Should().NotContain("logs/a.log");
        restarted.ViewModel.Filters.RestoreAutoGitIgnoreCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public void A_chosen_file_is_stored_relative_to_the_root()
    {
        using var host = CreateHost();
        var viewModel = host.ViewModel;
        host.FilePicker.FileToOpen = Path.Combine(host.ProjectRoot, "rules", "review.gitignore");

        viewModel.Filters.ChooseGitIgnoreCommand.Execute(null);
        host.WaitForPlan();

        viewModel.Filters.GitIgnoreMode.Should().Be(GitIgnoreMode.Custom);
        viewModel.Filters.GitIgnorePath.Should().Be("rules/review.gitignore");
        viewModel.Filters.GitIgnoreModeText.Should().Be("File: rules/review.gitignore");
        PlanPaths(host).Should().Contain(["logs/a.log", "src/b.log"]).And.NotContain("build/out.txt", "only the chosen file applies: 'build/'");
    }

    [Fact]
    public void Another_root_gets_its_own_automatic_rules()
    {
        using var host = CreateHost();
        var other = Path.Combine(_testDirectory, "other");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, ".gitignore"), "*.md\n");

        host.ViewModel.SetRoot(other);
        host.RunPostedCallbacksUntil(() => !host.ViewModel.Filters.GitIgnore.IsLoading);

        var result = host.ViewModel.Filters.GitIgnore.Current!;
        result.Sources.Should().ContainSingle().Which.FilePath.Should().Be(Path.Combine(other, ".gitignore"));
        host.ViewModel.Filters.GitIgnore.StatusText.Should().Be("Using: .gitignore — 1 rule(s)");
        result.Filter!.IsIgnored("notes.md", false).Should().BeTrue();
        result.Filter.IsIgnored("a.log", false).Should().BeFalse("the rules of the previous root do not apply");
    }

    [Fact]
    public void An_edit_of_a_gitignore_on_disk_applies_at_once()
    {
        using var host = CreateHost();
        PlanPaths(host).Should().Contain("src/Program.cs");

        File.AppendAllText(Path.Combine(host.ProjectRoot, ".gitignore"), "*.cs\n");

        host.RunPostedCallbacksUntil(() => !host.ViewModel.Filters.GitIgnore.IsLoading && !PlanPaths(host).Contains("src/Program.cs"));
        host.ViewModel.Filters.GitIgnore.StatusText.Should().Be("Using: .gitignore (+1 nested) — 4 rule(s)");
    }

    [Fact]
    public void The_watched_files_follow_the_mode_and_a_change_loads_the_rules_again()
    {
        var watcher = new RecordingWatcher();
        using var host = CreateHost(watcher: watcher);
        var watch = watcher.Watches.Last();
        watch.Root.Should().Be(host.ProjectRoot);
        watch.Nested.Should().BeTrue("every .gitignore inside the root is watched in automatic mode");
        watch.Files.Should().Contain(Path.Combine(host.ProjectRoot, ".gitignore"));

        File.AppendAllText(Path.Combine(host.ProjectRoot, ".gitignore"), "*.cs\n");
        watch.Changed();
        host.RunPostedCallbacksUntil(() => host.ViewModel.Filters.GitIgnore.StatusText.Contains("4 rule(s)", StringComparison.Ordinal));
        PlanPaths(host).Should().NotContain("src/Program.cs");

        host.ViewModel.Filters.RemoveGitIgnoreCommand.Execute(null);
        host.WaitForPlan();
        watcher.ActiveWatches.Should().Be(0, "nothing is watched while the rules are off");

        host.FilePicker.FileToOpen = Path.Combine(host.ProjectRoot, "rules", "review.gitignore");
        host.ViewModel.Filters.ChooseGitIgnoreCommand.Execute(null);
        host.WaitForPlan();
        watcher.Watches.Last().Should().Match<RecordingWatcher.Watch>(last => !last.Nested && last.Files.Single() == host.FilePicker.FileToOpen);
        watcher.ActiveWatches.Should().Be(1);
    }

    [Fact]
    public void A_new_nested_gitignore_applies_at_once()
    {
        using var host = CreateHost();

        File.WriteAllText(Path.Combine(host.ProjectRoot, "src", "sub", ".gitignore"), "*.txt\n");

        host.RunPostedCallbacksUntil(() => host.ViewModel.Filters.GitIgnore.StatusText.Contains("+2 nested", StringComparison.Ordinal));
        host.ViewModel.Filters.GitIgnore.Current!.Filter!.IsIgnored("src/sub/x.txt", false).Should().BeTrue();
    }

    [Fact]
    public void The_report_waits_for_the_search_of_the_nested_files()
    {
        using var loader = new HeldLoader();
        using var host = CreateHost(loader);
        var export = host.ViewModel.Export;
        PlanPaths(host).Should().Contain("src/sub/x.txt");
        loader.HoldNestedSearch();
        // A new nested file: its rules are known only when the search ends.
        File.WriteAllText(Path.Combine(host.ProjectRoot, "src", "sub", ".gitignore"), "*.txt\n");
        host.ViewModel.RefreshCommand.Execute(null);

        export.GenerateReportCommand.Execute(null);
        host.RunPostedCallbacksFor(TimeSpan.FromMilliseconds(300));
        export.IsGeneratingReport.Should().BeTrue("the nested .gitignore files are still being searched");
        export.GenerationStatus.Should().Be("Preparing report generation...");

        loader.Release();
        host.RunPostedCallbacksUntil(() => !export.IsGeneratingReport);

        var report = File.ReadAllText(export.LastOutputPath!);
        report.Should().NotContain("src/sub/x.txt", "the report uses the rules of the finished search")
            .And.Contain("src/keep.log");
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private ViewModelTestHost CreateHost(IGitIgnoreLoader? loader = null, IGitIgnoreWatcher? watcher = null)
    {
        return new ViewModelTestHost(_testDirectory, root =>
        {
            Write(root, ".gitignore", "*.log\nbuild/\n");
            Write(root, "src/.gitignore", "!keep.log\n");
            Write(root, "rules/review.gitignore", "build/\n");
            Write(root, "logs/a.log", "a\n");
            Write(root, "src/keep.log", "keep\n");
            Write(root, "src/b.log", "b\n");
            Write(root, "src/sub/x.txt", "x\n");
            Write(root, "build/out.txt", "out\n");
            return new ViewModelTestHost.StubInventoryStore(DiskSnapshot(root));
        }, gitIgnoreLoader: loader, gitIgnoreWatcher: watcher);
    }

    private static HashSet<string> PlanPaths(ViewModelTestHost host)
    {
        host.WaitForPlan();
        return host.PlanService.Current!.Items.Select(item => item.RelativePath).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The inventory of the project as it is on disk (without the program folder).</summary>
    private static FileInventorySnapshot DiskSnapshot(string root)
    {
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => (Path: path, Relative: Path.GetRelativePath(root, path).Replace('\\', '/')))
            .Where(file => !file.Relative.StartsWith("files-collector/", StringComparison.Ordinal))
            .Select(file => new FileInventoryEntry(file.Path, file.Relative, Path.GetExtension(file.Path), new FileInfo(file.Path).Length, false, false, true, null))
            .ToList();
        return new FileInventorySnapshot
        {
            RootPath = root,
            Files = files,
            ExtensionCounts = files.GroupBy(file => file.Extension, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase)
        };
    }

    private static void Write(string root, string relativePath, string content)
    {
        var path = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    /// <summary>Records what is watched; a test plays a change by calling <see cref="Watch.Changed"/>.</summary>
    private sealed class RecordingWatcher : IGitIgnoreWatcher
    {
        public List<Watch> Watches { get; } = [];

        public int ActiveWatches => Watches.Count(watch => !watch.IsDisposed);

        IDisposable IGitIgnoreWatcher.Watch(string rootPath, bool watchNested, IReadOnlyCollection<string> files, Action changed)
        {
            var watch = new Watch(rootPath, watchNested, files.ToArray(), changed);
            Watches.Add(watch);
            return watch;
        }

        public sealed record Watch(string Root, bool Nested, string[] Files, Action Changed) : IDisposable
        {
            public bool IsDisposed { get; private set; }

            public void Dispose() => IsDisposed = true;
        }
    }

    /// <summary>The real loader, whose search of the nested files can be held.</summary>
    private sealed class HeldLoader : IGitIgnoreLoader, IDisposable
    {
        private readonly GitIgnoreLoader _loader = new(NullLogger<GitIgnoreLoader>.Instance);
        private readonly ManualResetEventSlim _gate = new(initialState: true);

        public void HoldNestedSearch() => _gate.Reset();

        public void Release() => _gate.Set();

        public GitIgnoreLoadResult Load(GitIgnoreLoadRequest request, CancellationToken cancellationToken)
        {
            if (request.IncludeNested)
            {
                _gate.Wait(TimeSpan.FromSeconds(10), CancellationToken.None);
            }

            return _loader.Load(request, cancellationToken);
        }

        public void Dispose()
        {
            _gate.Set();
            _gate.Dispose();
        }
    }
}
