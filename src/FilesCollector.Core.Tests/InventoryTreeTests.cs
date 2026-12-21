using FilesCollector.Core.Inventory;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.FileSystem;
using FilesCollector.Infrastructure.Inventory;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>The folder index of a snapshot, from which the tree is read.</summary>
public sealed class InventoryTreeTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Each_folder_lists_its_folders_then_its_files_by_name()
    {
        var tree = InventoryTree.Build(Snapshot(
            ["b.txt", "A.txt", "src/z.cs", "src/a.cs", "src/app/x.cs", "Docs/readme.md"],
            ["src", "src/app", "empty", "Docs"]));

        tree.Root.Folders.Select(folder => folder.Name).Should().Equal("Docs", "empty", "src");
        tree.Root.Files.Select(file => file.RelativePath).Should().Equal("A.txt", "b.txt");
        tree.TryGetFolder("src", out var src).Should().BeTrue();
        src!.Folders.Select(folder => folder.RelativePath).Should().Equal("src/app");
        src.Files.Select(file => file.RelativePath).Should().Equal("src/a.cs", "src/z.cs");
        tree.TryGetFolder("empty", out var empty).Should().BeTrue();
        empty!.HasChildren.Should().BeFalse();
        src.HasChildren.Should().BeTrue();
        tree.FolderCount.Should().Be(5);
        tree.Root.RelativePath.Should().BeEmpty();
        tree.Root.Entry.Should().BeNull();
    }

    [Fact]
    public void A_folder_known_only_from_its_files_is_an_ordinary_walked_folder()
    {
        var tree = InventoryTree.Build(Snapshot(["one/two/three.txt"], []));

        tree.TryGetFolder("one", out var one).Should().BeTrue();
        one!.Entry.Should().BeNull();
        one.IsTraversed.Should().BeTrue();
        one.Folders.Should().ContainSingle().Which.RelativePath.Should().Be("one/two");
        tree.TryGetFolder("one/two", out var two).Should().BeTrue();
        two!.Files.Should().ContainSingle();
    }

    [Fact]
    public void A_recorded_directory_keeps_its_state_and_names_compare_ignoring_case()
    {
        var snapshot = Snapshot(["src/a.cs"], ["src"]);
        snapshot.Directories.Add(new DirectoryInventoryEntry(".git", false, false, true, null, false, IsTraversed: false));
        snapshot.SortByPath();

        var tree = InventoryTree.Build(snapshot);

        tree.TryGetFolder(".GIT", out var git).Should().BeTrue("paths compare ignoring case, as on Windows");
        git!.IsTraversed.Should().BeFalse();
        git.Entry.Should().BeSameAs(snapshot.Directories[0]);
        tree.TryGetFolder("missing", out _).Should().BeFalse();
        tree.Snapshot.Should().BeSameAs(snapshot);
    }

    [Fact]
    public void Directories_out_of_order_still_get_their_own_entries()
    {
        var snapshot = new FileInventorySnapshot
        {
            RootPath = Path.GetFullPath("/root"),
            Directories =
            [
                new DirectoryInventoryEntry("a/b", false, false, true, null, false, true),
                new DirectoryInventoryEntry("a", true, false, true, null, false, true),
            ]
        };

        var tree = InventoryTree.Build(snapshot);

        tree.TryGetFolder("a", out var a).Should().BeTrue();
        a!.Entry.Should().BeSameAs(snapshot.Directories[1], "the parent met first through \"a/b\" gets its own entry");
        a.Folders.Should().ContainSingle().Which.Entry.Should().BeSameAs(snapshot.Directories[0]);
        tree.Root.Folders.Should().ContainSingle();
    }

    [Fact]
    public void Names_that_differ_only_in_case_are_ordered_by_ordinal_value()
    {
        var tree = InventoryTree.Build(Snapshot(["readme.md", "README.md", "Readme.md"], []));

        tree.Root.Files.Select(file => file.RelativePath).Should().Equal("README.md", "Readme.md", "readme.md");
    }

    [Fact]
    public void The_index_of_a_walk_holds_every_folder_and_file_once()
    {
        var root = Path.Combine(_testDirectory, "root");
        foreach (var path in new[] { "a/b/c.txt", "a/d.txt", "e.txt", "f/g/h/i.txt" })
        {
            var fullPath = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllText(fullPath, "x");
        }

        Directory.CreateDirectory(Path.Combine(root, "empty"));
        var store = new JsonFileInventoryStore(new AppPaths(Path.Combine(_testDirectory, "app", "FilesCollector.exe"), Path.Combine(_testDirectory, "local")), new WindowsFileSystem());
        var snapshot = store.Refresh(root, null, false, null, CancellationToken.None);

        var tree = InventoryTree.Build(snapshot);

        tree.FolderCount.Should().Be(snapshot.Directories.Count + 1);
        Flatten(tree.Root).Select(file => file.RelativePath).Should().BeEquivalentTo(snapshot.Files.Select(file => file.RelativePath));
        foreach (var directory in snapshot.Directories)
        {
            tree.TryGetFolder(directory.RelativePath, out var folder).Should().BeTrue();
            folder!.Entry.Should().BeSameAs(directory);
        }
    }

    private static IEnumerable<FileInventoryEntry> Flatten(InventoryFolder folder)
    {
        return folder.Files.Concat(folder.Folders.SelectMany(Flatten));
    }

    private static FileInventorySnapshot Snapshot(string[] files, string[] directories)
    {
        var snapshot = new FileInventorySnapshot
        {
            RootPath = Path.GetFullPath("/root"),
            Files = [.. files.Select(path => new FileInventoryEntry(Path.Join("/root", path), path, Path.GetExtension(path), 1, false, false, true, null))],
            Directories = [.. directories.Select(path => new DirectoryInventoryEntry(path, false, false, true, null, false, true))]
        };
        snapshot.SortByPath();
        return snapshot;
    }
}
