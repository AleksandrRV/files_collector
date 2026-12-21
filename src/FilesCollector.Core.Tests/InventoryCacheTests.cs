using System.Text;
using System.Text.Json;
using FilesCollector.Core.Inventory;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.FileSystem;
using FilesCollector.Infrastructure.Inventory;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>
/// The compact inventory cache (schema 5): what is saved loads back exactly, it takes a fraction
/// of the previous format, and anything else — an older schema, another root, a damaged
/// file — is not used.
/// </summary>
public sealed class InventoryCacheTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;
    private readonly JsonFileInventoryStore _store;

    public InventoryCacheTests()
    {
        _paths = new AppPaths(Path.Combine(_testDirectory, "app", "FilesCollector.exe"), Path.Combine(_testDirectory, "local"));
        _store = new JsonFileInventoryStore(_paths, new WindowsFileSystem());
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, recursive: true);
        }
    }

    [Fact]
    public void A_saved_inventory_loads_back_exactly()
    {
        var root = Path.Combine(_testDirectory, "root");
        foreach (var path in new[] { "Program.cs", "src/app/Service.cs", "src/app/Ünïcödé файл.txt", "docs/a b/readme.md", ".hidden/token", "noextension", "src/z.CS", ".git/HEAD" })
        {
            var fullPath = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllText(fullPath, new string('x', path.Length));
        }

        Directory.CreateDirectory(Path.Combine(root, "empty", "nested empty"));

        var walked = _store.Refresh(root, null, followReparsePoints: false, progress: null, CancellationToken.None);
        _store.Save(walked);

        var loaded = _store.Load(root);

        loaded.Should().NotBeNull();
        loaded!.Files.Should().Equal(walked.Files);
        loaded.Directories.Should().Equal(walked.Directories);
        loaded.Directories.Select(directory => directory.RelativePath).Should().Equal(".git", ".hidden", "docs", "docs/a b", "empty", "empty/nested empty", "src", "src/app");
        loaded.Directories.Single(directory => directory.RelativePath == ".git").IsTraversed.Should().BeFalse("version-control metadata is not walked");
        loaded.ExtensionCounts.Should().BeEquivalentTo(walked.ExtensionCounts);
        loaded.RootPath.Should().Be(walked.RootPath);
        loaded.FollowsReparsePoints.Should().BeFalse();
        loaded.CreatedAt.Should().Be(walked.CreatedAt);
        loaded.SchemaVersion.Should().Be(FileInventorySnapshot.CurrentSchemaVersion);
        Directory.EnumerateFiles(_paths.CacheDirectory).Should().ContainSingle("the temporary file is replaced, not left behind");
    }

    [Fact]
    public void Every_attribute_of_an_entry_survives_the_cache()
    {
        var root = Path.GetFullPath(Path.Combine(_testDirectory, "attributes"));
        var snapshot = Snapshot(root,
            Entry(root, "denied.bin", null, accessible: false, error: "Access to the path is denied."),
            Entry(root, "dir/hidden.txt", 0, hidden: true),
            Entry(root, "dir/system.sys", long.MaxValue, system: true),
            Entry(root, "link.txt", 12, reparse: true),
            Entry(root, "z/quote\"and\\backslash.txt", 3));
        snapshot.FollowsReparsePoints = true;
        snapshot.Directories =
        [
            new DirectoryInventoryEntry(".git", false, false, true, null, false, IsTraversed: false),
            new DirectoryInventoryEntry("denied", false, false, false, "Access to the path is denied.", false, false),
            new DirectoryInventoryEntry("dir", true, true, true, null, false, true),
            new DirectoryInventoryEntry("link", false, false, true, null, IsReparsePoint: true, false),
            new DirectoryInventoryEntry("Ünïcödé папка \"quoted\"", false, false, true, null, false, true),
        ];

        _store.Save(snapshot);
        var loaded = _store.Load(root);

        loaded!.Files.Should().Equal(snapshot.Files);
        loaded.Directories.Should().Equal(snapshot.Directories, "\"z\", only the parent of a file here, is not added");
        loaded.FollowsReparsePoints.Should().BeTrue();
    }

    [Fact]
    public void The_cache_takes_at_most_half_the_space_of_the_previous_format()
    {
        // A project-like tree: 20 thousand files in nested folders.
        var root = Path.GetFullPath(Path.Combine(_testDirectory, "C", "Users", "developer", "source", "repos", "project"));
        var files = new List<FileInventoryEntry>();
        for (var index = 0; index < 20_000; index++)
        {
            var folder = $"src/Module{index % 40}/Feature{index % 13}/{(index % 3 == 0 ? "Tests" : "Services")}";
            files.Add(Entry(root, $"{folder}/File{index}.{(index % 5 == 0 ? "json" : "cs")}", 1_000 + index));
        }

        var snapshot = Snapshot(root, [.. files.OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)]);
        // Every folder is recorded, as a walk records it.
        snapshot.Directories = [.. files
            .SelectMany(file => Ancestors(file.RelativePath))
            .Distinct()
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(path => new DirectoryInventoryEntry(path, false, false, true, null, false, true))];
        _store.Save(snapshot);
        var compact = new FileInfo(Directory.EnumerateFiles(_paths.CacheDirectory).Single()).Length;

        // Schema 3 serialized the snapshot object as it is, with full paths and property names.
        var previous = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(new { SchemaVersion = 3, snapshot.RootPath, snapshot.CreatedAt, snapshot.FollowsReparsePoints, snapshot.Files, snapshot.ExtensionCounts }));

        compact.Should().BeLessThanOrEqualTo(previous / 2, "the compact cache keeps relative paths grouped by folder and no property names, folders included (here {0:F1} times smaller)", (double)previous / compact);
        _store.Load(root)!.Files.Should().Equal(snapshot.Files);
    }

    [Fact]
    public void A_cache_of_an_older_schema_is_not_used()
    {
        var root = Path.GetFullPath(Path.Combine(_testDirectory, "old"));
        var snapshot = Snapshot(root, Entry(root, "a.txt", 1));
        _store.Save(snapshot);
        var cachePath = Directory.EnumerateFiles(_paths.CacheDirectory).Single();
        File.WriteAllText(cachePath, JsonSerializer.Serialize(new { SchemaVersion = 3, RootPath = root, snapshot.Files, snapshot.ExtensionCounts }));

        _store.Load(root).Should().BeNull("a schema 3 cache is rebuilt by a walk");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"schema\":S,\"root\":\"X\",\"directories\":[\"\"],\"files\":[[5,\"a.txt\",1,0]]}")]
    [InlineData("{\"schema\":S,\"root\":\"X\",\"directories\":[\"\"],\"files\":[[0,\"a.txt\",\"one\",0]]}")]
    [InlineData("{\"schema\":S,\"root\":\"X\",\"directories\":[\"\"],\"files\":[[0,\"a.txt\",1,0]")]
    [InlineData("{\"schema\":S,\"root\":\"X\",\"directories\":[\"\",[1,0]],\"files\":[]}")]
    [InlineData("{\"schema\":S,\"root\":\"X\",\"directories\":[\"\",[\"a\"]],\"files\":[]}")]
    [InlineData("{\"schema\":S,\"root\":\"X\",\"directories\":[\"\",[\"a\",16,\"error\",1]],\"files\":[]}")]
    [InlineData("{\"schema\":S,\"root\":\"X\",\"directories\":[\"\",7],\"files\":[]}")]
    [InlineData("{\"schema\":NEXT,\"root\":\"X\",\"directories\":[],\"files\":[]}")]
    [InlineData("[1, 2, 3]")]
    public void A_damaged_cache_is_not_used(string content)
    {
        var root = Path.GetFullPath(Path.Combine(_testDirectory, "damaged"));
        _store.Save(Snapshot(root, Entry(root, "a.txt", 1)));
        var cachePath = Directory.EnumerateFiles(_paths.CacheDirectory).Single();
        File.WriteAllText(cachePath, content
            .Replace("\"X\"", JsonSerializer.Serialize(root), StringComparison.Ordinal)
            .Replace(":S,", $":{FileInventorySnapshot.CurrentSchemaVersion},", StringComparison.Ordinal)
            .Replace(":NEXT,", $":{FileInventorySnapshot.CurrentSchemaVersion + 1},", StringComparison.Ordinal));

        _store.Load(root).Should().BeNull();
    }

    [Fact]
    public void A_cache_of_another_root_or_none_at_all_is_not_used()
    {
        var root = Path.GetFullPath(Path.Combine(_testDirectory, "mine"));
        _store.Load(root).Should().BeNull("there is no cache yet");
        _store.Save(Snapshot(root, Entry(root, "a.txt", 1)));
        var cachePath = Directory.EnumerateFiles(_paths.CacheDirectory).Single();
        var other = Path.GetFullPath(Path.Combine(_testDirectory, "other"));
        File.WriteAllText(cachePath, File.ReadAllText(cachePath).Replace(JsonSerializer.Serialize(root)[1..^1], JsonSerializer.Serialize(other)[1..^1], StringComparison.Ordinal));

        _store.Load(root).Should().BeNull("the cache names another root");
    }

    [Fact]
    public void Unknown_properties_are_ignored()
    {
        var root = Path.GetFullPath(Path.Combine(_testDirectory, "extended"));
        _store.Save(Snapshot(root, Entry(root, "a.txt", 1)));
        var cachePath = Directory.EnumerateFiles(_paths.CacheDirectory).Single();
        var schema = $"{{\"schema\":{FileInventorySnapshot.CurrentSchemaVersion},";
        var content = File.ReadAllText(cachePath);
        content.Should().StartWith(schema);
        File.WriteAllText(cachePath, content.Replace(schema, "{\"future\":{\"nested\":[1,{\"x\":2}]}," + schema[1..], StringComparison.Ordinal));

        _store.Load(root)!.Files.Should().ContainSingle().Which.RelativePath.Should().Be("a.txt");
    }

    private static IEnumerable<string> Ancestors(string relativePath)
    {
        for (var slash = relativePath.IndexOf('/'); slash > 0; slash = relativePath.IndexOf('/', slash + 1))
        {
            yield return relativePath[..slash];
        }
    }

    internal static FileInventorySnapshot Snapshot(string root, params FileInventoryEntry[] files)
    {
        var snapshot = new FileInventorySnapshot { RootPath = root, CreatedAt = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.FromHours(3)), Files = [.. files] };
        foreach (var file in files)
        {
            snapshot.ExtensionCounts[file.Extension] = snapshot.ExtensionCounts.TryGetValue(file.Extension, out var count) ? count + 1 : 1;
        }

        return snapshot;
    }

    internal static FileInventoryEntry Entry(string root, string relativePath, long? size, bool hidden = false, bool system = false, bool accessible = true, string? error = null, bool reparse = false)
    {
        return new FileInventoryEntry(
            Path.Join(root, relativePath.Replace('/', Path.DirectorySeparatorChar)),
            relativePath,
            FileSystem.FileExtensions.FromFileName(Path.GetFileName(relativePath)),
            size,
            hidden,
            system,
            accessible,
            error,
            reparse);
    }
}

/// <summary>The cache is written a while after the last change, once, and at once when asked to.</summary>
public sealed class InventoryCacheWriterTests : IDisposable
{
    private readonly ManualTimeProvider _time = new();
    private readonly RecordingStore _store = new();
    private readonly InventoryCacheWriter _writer;

    public InventoryCacheWriterTests()
    {
        _writer = new InventoryCacheWriter(_store, new RecordingLogger(), TimeSpan.FromSeconds(5), _time);
    }

    public void Dispose()
    {
        _writer.Dispose();
    }

    [Fact]
    public void A_snapshot_is_written_after_the_delay()
    {
        var snapshot = InventoryCacheTests.Snapshot("/root");

        _writer.Schedule(snapshot);
        _time.Advance(TimeSpan.FromSeconds(4.9));
        _store.Saved.Should().BeEmpty();
        _writer.HasPending.Should().BeTrue();
        _time.Advance(TimeSpan.FromSeconds(0.1));

        _store.Saved.Should().Equal(snapshot);
        _writer.HasPending.Should().BeFalse();
    }

    [Fact]
    public void Changes_that_keep_coming_lead_to_one_write_of_the_newest()
    {
        var snapshots = Enumerable.Range(0, 5).Select(_ => InventoryCacheTests.Snapshot("/root")).ToList();

        foreach (var snapshot in snapshots)
        {
            _writer.Schedule(snapshot);
            _time.Advance(TimeSpan.FromSeconds(3));
        }

        _store.Saved.Should().BeEmpty("each change starts the delay over");
        _time.Advance(TimeSpan.FromSeconds(2));
        _store.Saved.Should().Equal(snapshots[^1]);
    }

    [Fact]
    public void Snapshots_of_different_roots_are_all_written()
    {
        var first = InventoryCacheTests.Snapshot("/first");
        var second = InventoryCacheTests.Snapshot("/second");

        _writer.Schedule(first);
        _writer.Schedule(second);
        _time.Advance(TimeSpan.FromSeconds(5));

        _store.Saved.Should().BeEquivalentTo([first, second]);
    }

    [Fact]
    public void Flush_writes_at_once_and_the_timer_then_has_nothing_left()
    {
        var snapshot = InventoryCacheTests.Snapshot("/root");
        _writer.Schedule(snapshot);

        _writer.Flush();
        _time.Advance(TimeSpan.FromSeconds(10));

        _store.Saved.Should().Equal(snapshot);
    }

    [Fact]
    public void An_older_snapshot_is_never_written_over_a_newer_one()
    {
        var older = InventoryCacheTests.Snapshot("/root");
        var newer = InventoryCacheTests.Snapshot("/root");
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        _store.BeforeSave = snapshot =>
        {
            if (ReferenceEquals(snapshot, older))
            {
                started.Set();
                release.Wait();
            }
        };

        // The timer writes the older snapshot slowly; meanwhile the newer one is flushed.
        _writer.Schedule(older);
        var timer = StartBlockedThread(() => _time.Advance(TimeSpan.FromSeconds(5)), () => started.IsSet);
        _writer.Schedule(newer);
        var flush = StartBlockedThread(_writer.Flush);
        release.Set();
        foreach (var thread in new[] { timer, flush })
        {
            thread.Join(TimeSpan.FromSeconds(10)).Should().BeTrue();
        }

        _store.Saved.Should().Equal(older, newer);
    }

    [Fact]
    public void A_snapshot_replaced_while_waiting_for_its_turn_is_not_written()
    {
        var other = InventoryCacheTests.Snapshot("/other");
        var older = InventoryCacheTests.Snapshot("/root");
        var newer = InventoryCacheTests.Snapshot("/root");
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        _store.BeforeSave = snapshot =>
        {
            if (ReferenceEquals(snapshot, other))
            {
                started.Set();
                release.Wait();
            }
        };

        // A slow write of another root holds the turn; meanwhile two flushes wait for it.
        // Dedicated threads: the thread pool may start a queued work item only later.
        _writer.Schedule(other);
        var timer = StartBlockedThread(() => _time.Advance(TimeSpan.FromSeconds(5)), () => started.IsSet);
        _writer.Schedule(older);
        var flush = StartBlockedThread(_writer.Flush);
        _writer.Schedule(newer);
        var secondFlush = StartBlockedThread(_writer.Flush);
        release.Set();
        foreach (var thread in new[] { timer, flush, secondFlush })
        {
            thread.Join(TimeSpan.FromSeconds(10)).Should().BeTrue();
        }

        _store.Saved.Should().Equal(other, newer);
    }

    [Fact]
    public void Disposing_drops_what_waits()
    {
        _writer.Schedule(InventoryCacheTests.Snapshot("/root"));

        _writer.Dispose();
        _time.Advance(TimeSpan.FromSeconds(10));
        _writer.Schedule(InventoryCacheTests.Snapshot("/root"));

        _store.Saved.Should().BeEmpty();
    }

    /// <summary>Starts <paramref name="action"/> on a new thread and returns once it waits (on a lock or an event).</summary>
    private static Thread StartBlockedThread(Action action, Func<bool>? isBlocked = null)
    {
        var thread = new Thread(() => action()) { IsBackground = true };
        thread.Start();
        SpinWait.SpinUntil(() => isBlocked?.Invoke() ?? (thread.ThreadState & ThreadState.WaitSleepJoin) != 0, TimeSpan.FromSeconds(10)).Should().BeTrue();
        return thread;
    }

    private sealed class RecordingStore : IFileInventoryStore
    {
        private readonly object _syncRoot = new();
        private readonly List<FileInventorySnapshot> _saved = [];

        public Action<FileInventorySnapshot>? BeforeSave { get; set; }

        public IReadOnlyList<FileInventorySnapshot> Saved
        {
            get
            {
                lock (_syncRoot)
                {
                    return [.. _saved];
                }
            }
        }

        public void Save(FileInventorySnapshot snapshot)
        {
            BeforeSave?.Invoke(snapshot);
            lock (_syncRoot)
            {
                _saved.Add(snapshot);
            }
        }

        public FileInventorySnapshot? Load(string rootPath) => throw new NotSupportedException();

        public FileInventorySnapshot ApplyChanges(FileInventorySnapshot snapshot, IReadOnlyCollection<string> changedPaths, IReadOnlyCollection<string>? excludedDirectories, CancellationToken cancellationToken) => throw new NotSupportedException();

        public FileInventorySnapshot Refresh(string rootPath, IReadOnlyCollection<string>? excludedDirectories, bool followReparsePoints, IProgress<InventoryRefreshProgress>? progress, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
