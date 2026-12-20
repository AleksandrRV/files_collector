using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.FileSystem;
using FilesCollector.Infrastructure.Inventory;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>The store keeps the inventory in the order of the plan, so the planner does not sort it again.</summary>
public sealed class InventoryOrderTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void A_refreshed_and_a_loaded_inventory_list_files_in_path_order()
    {
        var root = Path.Combine(_testDirectory, "root");
        // A depth-first walk visits "a" before "a-c", but "a-c/..." sorts before "a/...".
        foreach (var path in new[] { "a/z.txt", "a-c/y.txt", "b/x.txt", "B.txt", "a/b/w.txt" })
        {
            var fullPath = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllText(fullPath, "x");
        }

        var paths = new AppPaths(Path.Combine(_testDirectory, "app", "FilesCollector.exe"), Path.Combine(_testDirectory, "local"));
        var store = new JsonFileInventoryStore(paths, new WindowsFileSystem());

        var refreshed = store.Refresh(root, null, followReparsePoints: false, progress: null, CancellationToken.None);
        store.Save(refreshed);
        var loaded = store.Load(root);

        string[] expected = ["a-c/y.txt", "a/b/w.txt", "a/z.txt", "B.txt", "b/x.txt"];
        refreshed.Files.Select(file => file.RelativePath).Should().Equal(expected);
        loaded!.Files.Select(file => file.RelativePath).Should().Equal(expected);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }
}
