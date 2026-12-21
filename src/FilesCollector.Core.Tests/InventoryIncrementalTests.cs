using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Inventory;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.FileSystem;
using FilesCollector.Infrastructure.Inventory;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>
/// Changes applied to an inventory at their paths (<see cref="IFileInventoryStore.ApplyChanges"/>)
/// give the same inventory as a walk of the whole root, read only the changed paths, and
/// never modify the snapshot they start from.
/// </summary>
public sealed class InventoryIncrementalTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));
    private readonly string _root;
    private readonly string _outside;
    private readonly string _excluded;
    private readonly JsonFileInventoryStore _store;

    public InventoryIncrementalTests()
    {
        _root = Directory.CreateDirectory(Path.Combine(_testDirectory, "root")).FullName;
        _outside = Directory.CreateDirectory(Path.Combine(_testDirectory, "outside")).FullName;
        _excluded = Path.Combine(_root, "excluded");
        _store = new JsonFileInventoryStore(new AppPaths(Path.Combine(_testDirectory, "app", "FilesCollector.exe"), Path.Combine(_testDirectory, "local")), new WindowsFileSystem());
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(false, 3)]
    [InlineData(true, 4)]
    [InlineData(true, 5)]
    public void Random_changes_applied_at_their_paths_equal_a_walk_of_the_whole_root(bool followLinks, int seed)
    {
        var random = new Random(seed);
        Write("src/Program.cs", 20);
        Write("src/app/Service.cs", 40);
        Write("docs/readme.md", 10);
        Write(".hidden/secret.txt", 5);
        Write("excluded/skip.txt", 5);
        Write(".git/config", 5);
        var excluded = new[] { _excluded };
        var snapshot = _store.Refresh(_root, excluded, followLinks, null, CancellationToken.None);

        for (var round = 0; round < 40; round++)
        {
            var reported = new List<string>();
            for (var change = 0; change < 1 + random.Next(4); change++)
            {
                reported.AddRange(MakeRandomChange(random, followLinks));
            }

            var before = snapshot.Files.ToList();
            var directoriesBefore = snapshot.Directories.ToList();
            var applied = _store.ApplyChanges(snapshot, reported, excluded, CancellationToken.None);
            var walked = _store.Refresh(_root, excluded, followLinks, null, CancellationToken.None);

            snapshot.Files.Should().Equal(before, "the snapshot changes are applied to is never modified");
            snapshot.Directories.Should().Equal(directoriesBefore);
            var changed = string.Join(", ", reported.Select(path => Path.GetRelativePath(_root, path)));
            applied.Files.Should().Equal(walked.Files, "round {0} (seed {1}) changed {2}", round, seed, changed);
            applied.Directories.Should().Equal(walked.Directories, "round {0} (seed {1}) changed {2}", round, seed, changed);
            applied.ExtensionCounts.Should().BeEquivalentTo(walked.ExtensionCounts);
            applied.FollowsReparsePoints.Should().Be(followLinks);
            applied.RootPath.Should().Be(snapshot.RootPath);
            snapshot = applied;
        }
    }

    [Fact]
    public void Only_the_reported_paths_are_read()
    {
        Write("a.txt", 1);
        var counting = new CountingFileSystem(new WindowsFileSystem());
        var store = new JsonFileInventoryStore(new AppPaths(Path.Combine(_testDirectory, "app", "FilesCollector.exe"), Path.Combine(_testDirectory, "local")), counting);
        var snapshot = store.Refresh(_root, null, false, null, CancellationToken.None);
        counting.Reset();
        var reported = Write("deep/er/reported.txt", 3);
        Write("unreported.txt", 3);

        var applied = store.ApplyChanges(snapshot, [reported], null, CancellationToken.None);

        applied.Files.Select(file => file.RelativePath).Should().Equal("a.txt", "deep/er/reported.txt");
        counting.Listings.Should().Be(0, "a file is read on its own, no directory is listed");
        counting.Entries.Should().Be(3, "the file and its two folders (for hidden and link attributes)");
    }

    [Fact]
    public void Paths_inside_a_folder_that_is_walked_and_inside_version_control_are_not_read()
    {
        Write("a.txt", 1);
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        var counting = new CountingFileSystem(new WindowsFileSystem());
        var store = new JsonFileInventoryStore(new AppPaths(Path.Combine(_testDirectory, "app", "FilesCollector.exe"), Path.Combine(_testDirectory, "local")), counting);
        var snapshot = store.Refresh(_root, null, false, null, CancellationToken.None);
        counting.Reset();
        var files = new[] { Write("new/one.txt", 1), Write("new/two.txt", 2), Write(".git/objects/ab/cdef", 3), Write(".git/HEAD", 4) };

        var applied = store.ApplyChanges(snapshot, [.. files, Path.Combine(_root, "new")], null, CancellationToken.None);

        applied.Files.Select(file => file.RelativePath).Should().Equal("a.txt", "new/one.txt", "new/two.txt");
        counting.Listings.Should().Be(1, "the new folder is listed once");
        counting.Entries.Should().Be(1, "only the folder is read on its own: its files come with the listing, version control is skipped by name");
    }

    [Fact]
    public void A_file_named_like_a_version_control_folder_is_listed_as_a_walk_lists_it()
    {
        Write("a.txt", 1);
        var snapshot = _store.Refresh(_root, null, false, null, CancellationToken.None);
        var submodule = Write("lib/.git", 1);

        var applied = _store.ApplyChanges(snapshot, [submodule], null, CancellationToken.None);

        applied.Files.Should().Equal(_store.Refresh(_root, null, false, null, CancellationToken.None).Files);
        applied.Files.Select(file => file.RelativePath).Should().Contain("lib/.git");
    }

    [Fact]
    public void A_new_link_reported_through_a_path_inside_it_is_recorded_as_a_walk_records_it()
    {
        Write("a.txt", 1);
        var snapshot = _store.Refresh(_root, null, false, null, CancellationToken.None);
        var target = Directory.CreateDirectory(Path.Combine(_outside, "linked")).FullName;
        File.WriteAllText(Path.Combine(target, "inside.txt"), "x");
        Directory.CreateDirectory(Path.Combine(_root, "new"));
        Directory.CreateSymbolicLink(Path.Combine(_root, "new", "link"), target);

        var applied = _store.ApplyChanges(snapshot, [Path.Combine(_root, "new", "link", "inside.txt")], null, CancellationToken.None);

        applied.Directories.Should().Equal(_store.Refresh(_root, null, false, null, CancellationToken.None).Directories);
        applied.Directories.Select(directory => (directory.RelativePath, directory.IsReparsePoint, directory.IsTraversed)).Should().Equal(("new", false, true), ("new/link", true, false));
        applied.Files.Select(file => file.RelativePath).Should().Equal("a.txt");
    }

    [Fact]
    public void A_folder_that_cannot_be_listed_is_recorded_as_unreadable()
    {
        Write("readable/a.txt", 1);
        Write("unlistable/b.txt", 1);
        var store = new JsonFileInventoryStore(
            new AppPaths(Path.Combine(_testDirectory, "app", "FilesCollector.exe"), Path.Combine(_testDirectory, "local")),
            new FailingListingFileSystem(new WindowsFileSystem(), Path.Combine(_root, "unlistable")));

        var walked = store.Refresh(_root, null, false, null, CancellationToken.None);
        var applied = store.ApplyChanges(walked, [Path.Combine(_root, "unlistable")], null, CancellationToken.None);

        walked.Files.Select(file => file.RelativePath).Should().Equal("readable/a.txt");
        var unreadable = walked.Directories.Single(directory => directory.RelativePath == "unlistable");
        unreadable.IsAccessible.Should().BeFalse();
        unreadable.AccessError.Should().Be("Listing denied.");
        unreadable.IsTraversed.Should().BeFalse("its content is not in the inventory");
        walked.Directories.Single(directory => directory.RelativePath == "readable").Should().Match<DirectoryInventoryEntry>(directory => directory.IsAccessible && directory.IsTraversed);
        applied.Should().BeSameAs(walked, "an update reads the folder the same way");
    }

    [Fact]
    public void A_new_folder_is_walked_and_a_deleted_one_takes_its_files_along()
    {
        Write("keep.txt", 1);
        var snapshot = _store.Refresh(_root, null, false, null, CancellationToken.None);
        Write("new/one.cs", 1);
        Write("new/sub/two.cs", 1);

        var added = _store.ApplyChanges(snapshot, [Path.Combine(_root, "new")], null, CancellationToken.None);
        Directory.Delete(Path.Combine(_root, "new"), recursive: true);
        var removed = _store.ApplyChanges(added, [Path.Combine(_root, "new")], null, CancellationToken.None);

        added.Files.Select(file => file.RelativePath).Should().Equal("keep.txt", "new/one.cs", "new/sub/two.cs");
        added.Directories.Select(directory => directory.RelativePath).Should().Equal("new", "new/sub");
        added.ExtensionCounts.Should().BeEquivalentTo(new Dictionary<string, int> { [".txt"] = 1, [".cs"] = 2 });
        removed.Files.Select(file => file.RelativePath).Should().Equal("keep.txt");
        removed.Directories.Should().BeEmpty();
    }

    [Fact]
    public void A_file_reported_alone_brings_its_new_folders_along()
    {
        Write("keep.txt", 1);
        var snapshot = _store.Refresh(_root, null, false, null, CancellationToken.None);
        var file = Write("one/two/three.txt", 1);
        Directory.CreateDirectory(Path.Combine(_root, "one", "empty"));

        var applied = _store.ApplyChanges(snapshot, [file, Path.Combine(_root, "one", "empty")], null, CancellationToken.None);

        applied.Directories.Should().Equal(_store.Refresh(_root, null, false, null, CancellationToken.None).Directories);
        applied.Directories.Select(directory => directory.RelativePath).Should().Equal("one", "one/empty", "one/two");
    }

    [Fact]
    public void A_file_inside_a_hidden_folder_inherits_hidden()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".config"));
        if (!new DirectoryInfo(Path.Combine(_root, ".config")).Attributes.HasFlag(FileAttributes.Hidden))
        {
            File.SetAttributes(Path.Combine(_root, ".config"), FileAttributes.Directory | FileAttributes.Hidden);
        }

        var snapshot = _store.Refresh(_root, null, false, null, CancellationToken.None);
        var path = Write(".config/settings.json", 2);

        var applied = _store.ApplyChanges(snapshot, [path], null, CancellationToken.None);

        applied.Files.Should().ContainSingle().Which.IsHidden.Should().BeTrue();
    }

    [Fact]
    public void Nothing_new_returns_the_same_snapshot()
    {
        var path = Write("same.txt", 4);
        Write(".git/HEAD", 1);
        Write("excluded/x.txt", 1);
        var snapshot = _store.Refresh(_root, [_excluded], false, null, CancellationToken.None);
        File.WriteAllText(path, "abcd");

        var unchanged = _store.ApplyChanges(snapshot, [path, Path.Combine(_root, ".git", "HEAD"), Path.Combine(_excluded, "x.txt"), _root, Path.Combine(_testDirectory, "elsewhere.txt"), "?<>|"], [_excluded], CancellationToken.None);

        unchanged.Should().BeSameAs(snapshot, "a write of the same size, version control, excluded and outside paths change nothing the inventory records");
    }

    [Fact]
    public void Changes_under_a_link_that_is_not_followed_are_skipped()
    {
        var target = Directory.CreateDirectory(Path.Combine(_outside, "target")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(_root, "link"), target);
        var snapshot = _store.Refresh(_root, null, false, null, CancellationToken.None);
        File.WriteAllText(Path.Combine(target, "inside.txt"), "x");

        var applied = _store.ApplyChanges(snapshot, [Path.Combine(_root, "link", "inside.txt")], null, CancellationToken.None);

        applied.Should().BeSameAs(snapshot);
    }

    [Fact]
    public void Cancellation_stops_the_update()
    {
        var snapshot = _store.Refresh(_root, null, false, null, CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var apply = () => _store.ApplyChanges(snapshot, [Write("a.txt", 1)], null, cancellation.Token);

        apply.Should().Throw<OperationCanceledException>();
    }

    /// <summary>One random change of the tree; returns the paths a file system watcher reports for it (at least the topmost one).</summary>
    private IEnumerable<string> MakeRandomChange(Random random, bool followLinks)
    {
        var files = ExistingFiles().ToList();
        var directories = ExistingDirectories().ToList();
        var name = $"n{random.Next(1000)}";
        switch (random.Next(16))
        {
            case 0:
                var directory = directories.Count > 0 && random.Next(2) == 0 ? directories[random.Next(directories.Count)] : _root;
                var nested = random.Next(3) == 0 ? Path.Combine(directory, name, "inner") : directory;
                var created = Path.Combine(nested, $"{name}.{Pick(random, "cs", "txt", "json", "md", "")}".TrimEnd('.'));
                var topmost = FirstMissingAncestor(created);
                return TryWriteFull(created, random.Next(50)) is null ? [] : [topmost];
            case 1 when files.Count > 0:
                var deleted = files[random.Next(files.Count)];
                File.Delete(deleted);
                return [deleted];
            case 2 when files.Count > 0:
                var appended = files[random.Next(files.Count)];
                File.AppendAllText(appended, new string('x', 1 + random.Next(20)));
                return [appended];
            case 3:
                var folder = Path.Combine(directories.Count > 0 && random.Next(2) == 0 ? directories[random.Next(directories.Count)] : _root, name);
                if (Directory.Exists(folder) || File.Exists(folder))
                {
                    return [];
                }

                for (var index = 0; index < 1 + random.Next(3); index++)
                {
                    TryWriteFull(Path.Combine(folder, random.Next(2) == 0 ? "sub" : string.Empty, $"f{index}.cs"), index);
                }

                return [folder];
            case 4 when directories.Count > 0:
                var removed = directories[random.Next(directories.Count)];
                DeleteDirectory(removed);
                return [removed];
            case 5 when files.Count > 0:
                var renamedFile = files[random.Next(files.Count)];
                var newFileName = Path.Combine(Path.GetDirectoryName(renamedFile)!, $"{name}{Path.GetExtension(renamedFile)}");
                if (File.Exists(newFileName) || Directory.Exists(newFileName))
                {
                    return [];
                }

                File.Move(renamedFile, newFileName);
                return [renamedFile, newFileName];
            case 6 when directories.Count > 0:
                var renamedFolder = directories[random.Next(directories.Count)];
                var newFolderName = Path.Combine(Path.GetDirectoryName(renamedFolder)!, name);
                if (Directory.Exists(newFolderName) || File.Exists(newFolderName))
                {
                    return [];
                }

                Directory.Move(renamedFolder, newFolderName);
                return [renamedFolder, newFolderName];
            case 7 when files.Count > 0 && directories.Count > 0:
                var moved = files[random.Next(files.Count)];
                var destination = Path.Combine(directories[random.Next(directories.Count)], $"{name}.moved");
                if (File.Exists(destination) || Directory.Exists(destination) || !Directory.Exists(Path.GetDirectoryName(destination)))
                {
                    return [];
                }

                File.Move(moved, destination);
                return [moved, destination];
            case 8:
                return TryWriteFull(Path.Combine(_root, ".git", "objects", $"{name}"), 3) is { } versionControl ? [versionControl] : [];
            case 9:
                var hidden = Path.Combine(_root, $".{name}");
                return TryWriteFull(Path.Combine(hidden, "inside.txt"), 2) is null ? [] : [hidden];
            case 10:
                // A link to a folder of its own, outside the root (a target is never linked twice).
                var target = Directory.CreateDirectory(Path.Combine(_outside, $"target-{Guid.NewGuid():N}")).FullName;
                File.WriteAllText(Path.Combine(target, "linked.txt"), "linked");
                var link = Path.Combine(directories.Count > 0 ? directories[random.Next(directories.Count)] : _root, $"link-{name}");
                if (Directory.Exists(link) || File.Exists(link))
                {
                    return [];
                }

                Directory.CreateSymbolicLink(link, target);
                return [link];
            case 11:
                return TryWriteFull(Path.Combine(_excluded, $"{name}.txt"), 1) is { } excludedFile ? [excludedFile] : [];
            case 12 when files.Count > 0:
                // A file becomes a folder of the same name.
                var replaced = files[random.Next(files.Count)];
                File.Delete(replaced);
                TryWriteFull(Path.Combine(replaced, "now-a-folder.txt"), 1);
                return [replaced];
            case 13:
                // An empty folder.
                var empty = Path.Combine(directories.Count > 0 && random.Next(2) == 0 ? directories[random.Next(directories.Count)] : _root, $"empty-{name}");
                if (Directory.Exists(empty) || File.Exists(empty))
                {
                    return [];
                }

                Directory.CreateDirectory(empty);
                return [empty];
            case 14:
                // New folders reported only through the file created in them.
                var deep = Path.Combine(directories.Count > 0 && random.Next(2) == 0 ? directories[random.Next(directories.Count)] : _root, name, "deeper", $"{name}.txt");
                if (Directory.Exists(Path.GetDirectoryName(Path.GetDirectoryName(deep))) || File.Exists(Path.GetDirectoryName(Path.GetDirectoryName(deep))))
                {
                    return [];
                }

                return TryWriteFull(deep, 4) is { } deepFile ? [deepFile] : [];
            case 15:
                // A new folder with a link in it, reported only through a path inside the link.
                var outer = Path.Combine(directories.Count > 0 && random.Next(2) == 0 ? directories[random.Next(directories.Count)] : _root, $"holder-{name}");
                if (Directory.Exists(outer) || File.Exists(outer))
                {
                    return [];
                }

                var linkTarget = Directory.CreateDirectory(Path.Combine(_outside, $"target-{Guid.NewGuid():N}")).FullName;
                File.WriteAllText(Path.Combine(linkTarget, "inside.txt"), "inside");
                Directory.CreateDirectory(outer);
                Directory.CreateSymbolicLink(Path.Combine(outer, "link"), linkTarget);
                return [Path.Combine(outer, "link", "inside.txt")];
            default:
                _ = followLinks;
                return [];
        }
    }

    private IEnumerable<string> ExistingFiles()
    {
        return Directory.EnumerateFiles(_root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
            .Where(path => !IsSpecial(path));
    }

    private IEnumerable<string> ExistingDirectories()
    {
        return Directory.EnumerateDirectories(_root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
            .Where(path => !IsSpecial(path));
    }

    private bool IsSpecial(string path)
    {
        var relative = Path.GetRelativePath(_root, path).Replace('\\', '/');
        return relative.StartsWith(".git", StringComparison.Ordinal) || relative.StartsWith("excluded", StringComparison.Ordinal);
    }

    private static string FirstMissingAncestor(string path)
    {
        var current = path;
        while (Path.GetDirectoryName(current) is { } parent && !Directory.Exists(parent))
        {
            current = parent;
        }

        return current;
    }

    private static string Pick(Random random, params string[] values)
    {
        return values[random.Next(values.Length)];
    }

    private string Write(string relativePath, int size)
    {
        return WriteFull(Path.Combine(_root, relativePath), size);
    }

    /// <summary>Writes the file unless a folder stands at its path or a file where one of its folders should be; null then.</summary>
    private string? TryWriteFull(string path, int size)
    {
        if (Directory.Exists(path))
        {
            return null;
        }

        for (var parent = Path.GetDirectoryName(path); parent is not null && parent.Length > _root.Length; parent = Path.GetDirectoryName(parent))
        {
            if (File.Exists(parent))
            {
                return null;
            }
        }

        return WriteFull(path, size);
    }

    private static string WriteFull(string path, int size)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, new string('a', size));
        return path;
    }

    private static void DeleteDirectory(string path)
    {
        // Links inside are removed as links, not followed.
        foreach (var link in Directory.EnumerateDirectories(path, "*", new EnumerationOptions { RecurseSubdirectories = true }).Where(directory => new DirectoryInfo(directory).LinkTarget is not null).OrderByDescending(directory => directory.Length).ToList())
        {
            Directory.Delete(link);
        }

        Directory.Delete(path, recursive: true);
    }

    /// <summary>Fails to list one directory, as Windows does for a folder whose listing the user may not read.</summary>
    private sealed class FailingListingFileSystem(IFileSystem inner, string unlistable) : IFileSystem
    {
        public DirectoryReadResult GetChildren(string directoryPath, IReadOnlyCollection<string>? excludedDirectories)
        {
            return string.Equals(Path.GetFullPath(directoryPath), Path.GetFullPath(unlistable), StringComparison.Ordinal)
                ? new DirectoryReadResult([], "access_denied", "Listing denied.")
                : inner.GetChildren(directoryPath, excludedDirectories);
        }

        public FileSystemEntry? GetEntry(string path) => inner.GetEntry(path);
    }

    private sealed class CountingFileSystem(IFileSystem inner) : IFileSystem
    {
        public int Listings { get; private set; }

        public int Entries { get; private set; }

        public void Reset()
        {
            Listings = 0;
            Entries = 0;
        }

        public DirectoryReadResult GetChildren(string directoryPath, IReadOnlyCollection<string>? excludedDirectories)
        {
            Listings++;
            return inner.GetChildren(directoryPath, excludedDirectories);
        }

        public FileSystemEntry? GetEntry(string path)
        {
            Entries++;
            return inner.GetEntry(path);
        }
    }
}
