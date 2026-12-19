using System.Text;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Presets;
using FilesCollector.Infrastructure.Ignore;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>Finding and combining the ignore files: precedence, repositories, worktrees, the three modes.</summary>
public sealed class GitIgnoreLoaderTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "gitignore-" + Guid.NewGuid().ToString("N"));
    private readonly GitIgnoreLoader _loader = new(NullLogger<GitIgnoreLoader>.Instance);

    [Fact]
    public void A_nested_gitignore_decides_before_the_one_of_the_root()
    {
        var root = Path.Combine(_testDirectory, "project");
        Write(root, ".gitignore", "*.log\n");
        Write(root, "src/.gitignore", "!keep.log\n/gen\n");

        var filter = Load(root).Filter!;

        filter.IsIgnored("trace.log", false).Should().BeTrue();
        filter.IsIgnored("src/keep.log", false).Should().BeFalse("the deeper file decides");
        filter.IsIgnored("src/other.log", false).Should().BeTrue("no pattern of the deeper file matches it");
        filter.IsIgnored("src/gen", true).Should().BeTrue("'/gen' is anchored at its own folder");
        filter.IsIgnored("gen", true).Should().BeFalse("the rules of src/.gitignore do not reach outside src");
        filter.IsIgnored("src/a/gen", true).Should().BeFalse();
    }

    [Fact]
    public void A_gitignore_inside_an_ignored_folder_is_not_read()
    {
        var root = Path.Combine(_testDirectory, "project");
        Write(root, ".gitignore", "build/\n");
        Write(root, "build/.gitignore", "!keep.txt\n");

        var result = Load(root);

        result.Sources.Should().ContainSingle().Which.Kind.Should().Be(GitIgnoreSourceKind.Root);
        result.Filter!.IsIgnored("build/keep.txt", false).Should().BeTrue("Git never looks into an ignored folder");
    }

    [Fact]
    public void Info_exclude_applies_with_the_lowest_precedence()
    {
        var root = Path.Combine(_testDirectory, "repo");
        Write(root, ".git/info/exclude", "local.txt\n*.swp\noverride.txt\n");
        Write(root, ".gitignore", "!override.txt\n");

        var result = Load(root);

        result.RepositoryRoot.Should().Be(root);
        result.Sources.Select(source => source.Kind).Should().Equal(GitIgnoreSourceKind.Root, GitIgnoreSourceKind.InfoExclude);
        result.Filter!.IsIgnored("local.txt", false).Should().BeTrue();
        result.Filter.IsIgnored("src/edit.swp", false).Should().BeTrue();
        result.Filter.IsIgnored("override.txt", false).Should().BeFalse("every .gitignore comes before info/exclude");
    }

    [Fact]
    public void The_files_above_the_root_apply_when_the_root_is_a_folder_of_a_repository()
    {
        var repository = Path.Combine(_testDirectory, "repo");
        Write(repository, ".git/info/exclude", "secret.txt\n");
        Write(repository, ".gitignore", "*.bak\napp/generated/\n!app/keep.bak\n");
        Write(repository, "app/.gitignore", "*.tmp\n");
        Write(repository, "app/src/.gitignore", "!local.tmp\n");
        var root = Path.Combine(repository, "app", "src");

        var result = Load(root);

        result.RepositoryRoot.Should().Be(repository);
        result.Sources.Select(source => (source.Kind, Path.GetRelativePath(repository, source.FilePath).Replace('\\', '/'))).Should().Equal(
            (GitIgnoreSourceKind.Root, "app/src/.gitignore"),
            (GitIgnoreSourceKind.Ancestor, ".gitignore"),
            (GitIgnoreSourceKind.Ancestor, "app/.gitignore"),
            (GitIgnoreSourceKind.InfoExclude, ".git/info/exclude"));
        var filter = result.Filter!;
        filter.IsIgnored("x.bak", false).Should().BeTrue("the repository's rules reach into the root");
        filter.IsIgnored("x.tmp", false).Should().BeTrue();
        filter.IsIgnored("local.tmp", false).Should().BeFalse("the root's own file decides first");
        filter.IsIgnored("secret.txt", false).Should().BeTrue();
        filter.IsIgnored("generated", true).Should().BeFalse("'app/generated/' is app/generated, not app/src/generated");
    }

    [Fact]
    public void Of_the_folders_above_the_root_the_closest_decides()
    {
        var repository = Path.Combine(_testDirectory, "repo");
        Directory.CreateDirectory(Path.Combine(repository, ".git"));
        Write(repository, ".gitignore", "*.tmp\n!far.txt\n");
        Write(repository, "app/.gitignore", "!keep.tmp\nfar.txt\n");
        var root = Path.Combine(repository, "app", "src");
        Directory.CreateDirectory(root);

        var filter = Load(root).Filter!;

        filter.IsIgnored("keep.tmp", false).Should().BeFalse("app/.gitignore is closer than the top one");
        filter.IsIgnored("other.tmp", false).Should().BeTrue();
        filter.IsIgnored("far.txt", false).Should().BeTrue();
    }

    [Fact]
    public void A_worktree_takes_info_exclude_from_the_common_folder_of_the_repository()
    {
        var main = Path.Combine(_testDirectory, "main");
        Write(main, ".git/info/exclude", "from-common.txt\n");
        Write(main, ".git/worktrees/feature/commondir", "../..\n");
        var worktree = Path.Combine(_testDirectory, "feature");
        Write(worktree, ".git", $"gitdir: {Path.Combine(main, ".git", "worktrees", "feature")}\n");

        var result = Load(worktree);

        result.RepositoryRoot.Should().Be(worktree);
        result.Sources.Should().ContainSingle().Which.FilePath.Should().Be(Path.Combine(main, ".git", "info", "exclude"));
        result.Filter!.IsIgnored("from-common.txt", false).Should().BeTrue();
    }

    [Fact]
    public void Program_folders_and_git_metadata_are_not_searched_but_hidden_folders_are()
    {
        var root = Path.Combine(_testDirectory, "project");
        Write(root, "files-collector/.gitignore", "*\n");
        Write(root, ".git/sub/.gitignore", "*\n");
        Write(root, ".hidden/.gitignore", "*.cache\n");
        var hidden = Path.Combine(root, ".hidden");
        File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);

        var result = _loader.Load(new GitIgnoreLoadRequest(root, GitIgnoreMode.Auto, null, [Path.Combine(root, "files-collector")]), CancellationToken.None);

        result.Sources.Should().ContainSingle().Which.FilePath.Should().Be(Path.Combine(root, ".hidden", ".gitignore"));
    }

    [Fact]
    public void Linked_folders_are_not_followed()
    {
        var root = Path.Combine(_testDirectory, "project");
        Write(root, "real.txt", "x\n");
        var target = Path.Combine(_testDirectory, "elsewhere");
        Write(target, ".gitignore", "*\n");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(root, "link"), target);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Creating links needs a privilege on Windows; nothing to check without one.
            return;
        }

        Load(root).Sources.Should().BeEmpty("Git does not follow links");
    }

    [Fact]
    public void The_quick_load_reads_only_the_root_and_the_folders_above_it()
    {
        var root = Path.Combine(_testDirectory, "project");
        Write(root, ".gitignore", "*.log\n");
        Write(root, "src/.gitignore", "*.tmp\n");

        var quick = _loader.Load(new GitIgnoreLoadRequest(root, GitIgnoreMode.Auto, null, [], IncludeNested: false), CancellationToken.None);

        quick.Sources.Should().ContainSingle().Which.Kind.Should().Be(GitIgnoreSourceKind.Root);
        quick.Signature.Should().NotBe(Load(root).Signature, "the nested file changes the rules");
    }

    [Fact]
    public void A_folder_without_any_file_has_no_rules_but_its_files_are_watched()
    {
        var root = Path.Combine(_testDirectory, "project");
        Directory.CreateDirectory(root);

        var result = Load(root);

        result.Filter.Should().BeNull();
        result.Sources.Should().BeEmpty();
        result.RepositoryRoot.Should().BeNull();
        result.WatchedFiles.Should().Contain(Path.Combine(root, ".gitignore"), "a .gitignore created later applies at once");
    }

    [Fact]
    public void The_signature_changes_with_the_content_only()
    {
        var root = Path.Combine(_testDirectory, "project");
        Write(root, ".gitignore", "*.log\n");
        var first = Load(root).Signature;

        Load(root).Signature.Should().Be(first);
        Write(root, ".gitignore", "*.tmp\n");
        Load(root).Signature.Should().NotBe(first);
    }

    [Fact]
    public void A_chosen_file_applies_to_the_whole_root_and_is_resolved_from_the_root()
    {
        var root = Path.Combine(_testDirectory, "project");
        Write(root, "tools/review.gitignore", "/src/\n");
        Write(root, ".gitignore", "*.log\n");

        var result = _loader.Load(new GitIgnoreLoadRequest(root, GitIgnoreMode.Custom, "tools/review.gitignore", []), CancellationToken.None);

        result.Sources.Should().ContainSingle().Which.Should().Be(new GitIgnoreSource(Path.Combine(root, "tools", "review.gitignore"), GitIgnoreSourceKind.Custom, 1));
        result.Filter!.IsIgnored("src", true).Should().BeTrue("the patterns of a chosen file are relative to the root");
        result.Filter.IsIgnored("trace.log", false).Should().BeFalse("only the chosen file applies");
        result.WatchedFiles.Should().Equal(Path.Combine(root, "tools", "review.gitignore"));
    }

    [Fact]
    public void A_chosen_file_that_is_missing_is_reported_and_watched()
    {
        var root = Path.Combine(_testDirectory, "project");
        Directory.CreateDirectory(root);

        var result = _loader.Load(new GitIgnoreLoadRequest(root, GitIgnoreMode.Custom, "missing.gitignore", []), CancellationToken.None);

        result.Filter.Should().BeNull();
        result.Problem.Should().StartWith("The file was not found:");
        result.WatchedFiles.Should().Equal(Path.Combine(root, "missing.gitignore"));
    }

    [Fact]
    public void Off_applies_nothing()
    {
        var root = Path.Combine(_testDirectory, "project");
        Write(root, ".gitignore", "*\n");

        var result = _loader.Load(new GitIgnoreLoadRequest(root, GitIgnoreMode.Off, null, []), CancellationToken.None);

        result.Filter.Should().BeNull();
        result.Sources.Should().BeEmpty();
        result.WatchedFiles.Should().BeEmpty();
    }

    [Fact]
    public void A_canceled_search_stops()
    {
        var root = Path.Combine(_testDirectory, "project");
        Write(root, "a/b/.gitignore", "*\n");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var load = () => _loader.Load(new GitIgnoreLoadRequest(root, GitIgnoreMode.Auto, null, []), cancellation.Token);

        load.Should().Throw<OperationCanceledException>();
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private GitIgnoreLoadResult Load(string root)
    {
        return _loader.Load(new GitIgnoreLoadRequest(root, GitIgnoreMode.Auto, null, []), CancellationToken.None);
    }

    private static void Write(string root, string relativePath, string content)
    {
        var path = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }
}

/// <summary>The watcher notices edits of ignore files inside and outside the root.</summary>
public sealed class GitIgnoreWatcherTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "gitignore-watch-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void A_new_nested_gitignore_and_a_watched_file_elsewhere_are_noticed()
    {
        var root = Path.Combine(_testDirectory, "project");
        Directory.CreateDirectory(Path.Combine(root, "src", "deep"));
        var exclude = Path.Combine(_testDirectory, "repo", ".git", "info", "exclude");
        Directory.CreateDirectory(Path.GetDirectoryName(exclude)!);
        File.WriteAllText(exclude, "a\n");
        using var changed = new SemaphoreSlim(0);
        using var watch = new GitIgnoreWatcher().Watch(root, watchNested: true, [exclude], () => changed.Release());

        File.WriteAllText(Path.Combine(root, "src", "deep", ".gitignore"), "*.log\n");
        changed.Wait(Timeout).Should().BeTrue("a .gitignore inside the root was created");
        while (changed.Wait(TimeSpan.FromMilliseconds(200)))
        {
        }

        File.AppendAllText(exclude, "b\n");
        changed.Wait(Timeout).Should().BeTrue("the exclude file above the root changed");
        while (changed.Wait(TimeSpan.FromMilliseconds(200)))
        {
        }

        File.WriteAllText(Path.Combine(root, "src", "notes.txt"), "not an ignore file\n");
        changed.Wait(TimeSpan.FromMilliseconds(500)).Should().BeFalse("other files are not watched");
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }
}
