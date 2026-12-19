using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Reporting;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Signatures;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.Reporting;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>
/// The ZIP export: which files go in and where, names in UTF-8 with Cyrillic and spaces,
/// modification times, skipped files, the optional report, atomic writing.
/// </summary>
public sealed class ZipArchiveExporterTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 14, 30, 0, TimeSpan.FromHours(3));
    private static readonly string[] ArchivedPaths = ["src/App.cs", "docs/отчёт за год.txt", "my folder/file name.md", "assets/logo.png"];
    private static readonly byte[] PngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0xFF, 0x00, 0x7F];

    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "zip-" + Guid.NewGuid().ToString("N"));
    private readonly string _root;
    private readonly AppPaths _appPaths;
    private readonly ZipArchiveExporter _exporter;

    public ZipArchiveExporterTests()
    {
        _root = Path.Combine(_testDirectory, "Мой проект");
        _appPaths = new AppPaths(Path.Combine(_testDirectory, "app", "FilesCollector.exe"), Path.Combine(_testDirectory, "local"));
        var clock = new FixedClock(Now);
        _exporter = new ZipArchiveExporter(_appPaths, clock, new MarkdownReportWriter(_appPaths, clock, Array.Empty<ISignatureExtractor>()));
    }

    [Fact]
    public void The_archive_holds_the_full_and_signatures_files_under_the_root_folder()
    {
        var plan = Plan(
            Text("src/App.cs", "public sealed class App { }\r\n"),
            Text("docs/отчёт за год.txt", "Итоги года\n"),
            Text("my folder/file name.md", "# Title\n", CollectionMode.Signatures),
            File("assets/logo.png", PngBytes),
            Text("logs/big.log", "too large\n", CollectionMode.Listed, ReasonCodes.SizeLimit),
            Text("bin/out.dll", "excluded\n", CollectionMode.Excluded, ReasonCodes.ExcludedPattern));

        var result = _exporter.Export(Request(plan), false, null, CancellationToken.None);

        result.ArchivePath.Should().Be(Path.Combine(_appPaths.OutputsDirectory, "2026.12.18_14.30.00_Archive.zip"));
        result.RootFolderName.Should().Be("Мой проект");
        result.FileCount.Should().Be(4);
        result.TotalBytes.Should().Be(ArchivedPaths.Sum(path => new FileInfo(FullPath(path)).Length));
        result.Skipped.Should().BeEmpty();
        result.ReportFileName.Should().BeNull();
        Directory.GetFiles(_appPaths.OutputsDirectory).Should().Equal(result.ArchivePath);

        using var archive = ZipFile.OpenRead(result.ArchivePath);
        archive.Entries.Select(entry => entry.FullName).Should().BeEquivalentTo(
            "Мой проект/src/App.cs",
            "Мой проект/docs/отчёт за год.txt",
            "Мой проект/my folder/file name.md",
            "Мой проект/assets/logo.png");
        foreach (var entry in archive.Entries)
        {
            Read(entry).Should().Equal(System.IO.File.ReadAllBytes(FullPath(entry.FullName["Мой проект/".Length..])), $"{entry.FullName} is the original, byte for byte");
        }

        archive.GetEntry("Мой проект/assets/logo.png")!.CompressedLength.Should().Be(PngBytes.Length, "compressed formats are stored as they are");
    }

    [Fact]
    public void Names_outside_ASCII_are_marked_as_UTF_8()
    {
        var result = _exporter.Export(Request(Plan(Text("docs/отчёт за год.txt", "x\n"), Text("readme.txt", "x\n"))), false, null, CancellationToken.None);

        var flags = ReadCentralDirectoryFlags(result.ArchivePath);
        flags["Мой проект/docs/отчёт за год.txt"].Should().HaveFlag(ZipFlags.Utf8Names, "Explorer and unzip read the name as UTF-8 only with this flag");
    }

    [Fact]
    public void The_modification_time_of_each_file_is_kept()
    {
        var plan = Plan(Text("new.txt", "new\n"), Text("old.txt", "old\n"));
        var modified = new DateTime(2024, 5, 6, 7, 8, 10, DateTimeKind.Local);
        System.IO.File.SetLastWriteTime(FullPath("new.txt"), modified);
        System.IO.File.SetLastWriteTime(FullPath("old.txt"), new DateTime(1975, 1, 1, 0, 0, 0, DateTimeKind.Local));

        var result = _exporter.Export(Request(plan), false, null, CancellationToken.None);

        using var archive = ZipFile.OpenRead(result.ArchivePath);
        archive.GetEntry("Мой проект/new.txt")!.LastWriteTime.DateTime.Should().Be(modified);
        archive.GetEntry("Мой проект/old.txt")!.LastWriteTime.DateTime.Should().Be(new DateTime(1980, 1, 1), "ZIP cannot store times before 1980");
    }

    [Fact]
    public void Files_that_cannot_be_read_are_skipped_and_listed()
    {
        var plan = Plan(
            Text("ok.txt", "ok\n"),
            Text("deleted.txt", "gone\n"),
            Text("now-a-folder.txt", "x\n"),
            Text("locked.txt", "locked\n"),
            Text("grown.log", "1234567890123456789\n"));
        System.IO.File.Delete(FullPath("deleted.txt"));
        System.IO.File.Delete(FullPath("now-a-folder.txt"));
        Directory.CreateDirectory(FullPath("now-a-folder.txt"));
        // Windows refuses to open a file locked by another program; elsewhere there are no such locks.
        using var locker = OperatingSystem.IsWindows() ? new FileStream(FullPath("locked.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null;

        var result = _exporter.Export(Request(plan, maxFileSizeBytes: 10), false, null, CancellationToken.None);

        var skipped = result.Skipped.ToDictionary(file => file.RelativePath);
        skipped["deleted.txt"].Reason.Should().Be(ReasonCodes.ReadFailed);
        skipped["deleted.txt"].Detail.Should().NotBeNullOrWhiteSpace();
        skipped["now-a-folder.txt"].Reason.Should().BeOneOf(ReasonCodes.ReadFailed, ReasonCodes.AccessDenied);
        skipped["grown.log"].Reason.Should().Be(ReasonCodes.SizeLimit, "the file grew beyond the limit after the inventory");
        if (OperatingSystem.IsWindows())
        {
            skipped["locked.txt"].Reason.Should().Be(ReasonCodes.ReadFailed);
        }

        using var archive = ZipFile.OpenRead(result.ArchivePath);
        archive.Entries.Select(entry => entry.FullName).Should().Contain("Мой проект/ok.txt")
            .And.NotContain(name => name.Contains("deleted") || name.Contains("folder") || name.Contains("grown"));
        result.FileCount.Should().Be(archive.Entries.Count);
    }

    [Fact]
    public void A_path_that_would_leave_the_root_folder_is_skipped()
    {
        var plan = new CollectionPlan(
        [
            Text("ok.txt", "ok\n"),
            new CollectionPlanItem(FullPath("ok.txt"), "../evil.txt", CollectionMode.Full, 3, null),
            new CollectionPlanItem(FullPath("ok.txt"), "a/./b.txt", CollectionMode.Full, 3, null)
        ],
        new Dictionary<string, int>());

        var result = _exporter.Export(Request(plan), false, null, CancellationToken.None);

        result.Skipped.Should().HaveCount(2).And.OnlyContain(file => file.Reason == ReasonCodes.InvalidPath);
        using var archive = ZipFile.OpenRead(result.ArchivePath);
        archive.Entries.Should().ContainSingle().Which.FullName.Should().Be("Мой проект/ok.txt");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_report_goes_to_the_top_of_the_archive_when_asked_for(bool createManifest)
    {
        var plan = Plan(Text("src/App.cs", "class App { }\n"), Text("notes.txt", "listed\n", CollectionMode.Listed, ReasonCodes.ContentOmitted));

        var result = _exporter.Export(Request(plan, createManifest: createManifest), true, null, CancellationToken.None);

        result.ReportFileName.Should().Be("2026.12.18_14.30.00_Archive.md");
        using var archive = ZipFile.OpenRead(result.ArchivePath);
        var names = archive.Entries.Select(entry => entry.FullName).ToList();
        names.Should().StartWith("2026.12.18_14.30.00_Archive.md");
        names.Should().Contain("Мой проект/src/App.cs").And.NotContain("Мой проект/notes.txt");
        names.Contains("2026.12.18_14.30.00_Archive.manifest.json").Should().Be(createManifest);
        var report = Encoding.UTF8.GetString(Read(archive.GetEntry(result.ReportFileName!)!));
        report.Should().StartWith(ReportFormat.Marker).And.Contain("class App { }").And.Contain("`notes.txt`");
        result.FileCount.Should().Be(1, "the report is not one of the original files");
        Directory.GetFiles(_appPaths.OutputsDirectory).Should().Equal(result.ArchivePath);
    }

    [Fact]
    public void A_canceled_export_leaves_nothing_behind()
    {
        var plan = Plan(Text("a.txt", "a\n"), Text("b.txt", "b\n"));
        using var cancellation = new CancellationTokenSource();

        var export = () => _exporter.Export(Request(plan), false, new SynchronousProgress(_ => cancellation.Cancel()), cancellation.Token);

        export.Should().Throw<OperationCanceledException>();
        Directory.GetFiles(_appPaths.OutputsDirectory).Should().BeEmpty("the archive appears only when it is complete");
    }

    [Fact]
    public void The_archive_appears_under_its_name_only_when_it_is_complete()
    {
        var plan = Plan(Text("a.txt", "a\n"), Text("b.txt", "b\n"));
        var seenWhileWriting = new List<string>();

        var result = _exporter.Export(
            Request(plan),
            false,
            new SynchronousProgress(_ => seenWhileWriting.AddRange(Directory.GetFiles(_appPaths.OutputsDirectory).Select(Path.GetFileName)!)),
            CancellationToken.None);

        seenWhileWriting.Should().NotBeEmpty().And.OnlyContain(name => name == Path.GetFileName(result.ArchivePath) + ".tmp");
        Directory.GetFiles(_appPaths.OutputsDirectory).Should().Equal(result.ArchivePath);
    }

    [Fact]
    public void A_name_that_is_taken_gets_a_suffix()
    {
        var plan = Plan(Text("a.txt", "a\n"));

        var first = _exporter.Export(Request(plan), false, null, CancellationToken.None);
        var second = _exporter.Export(Request(plan), false, null, CancellationToken.None);

        Path.GetFileName(first.ArchivePath).Should().Be("2026.12.18_14.30.00_Archive.zip");
        Path.GetFileName(second.ArchivePath).Should().Be("2026.12.18_14.30.00_Archive_01.zip");
    }

    [Fact]
    public void Progress_reports_the_archive_stage()
    {
        var plan = Plan(Text("a.txt", "a\n"), Text("b.txt", "b\n"));
        var reports = new List<ReportGenerationProgress>();

        _exporter.Export(Request(plan), false, new SynchronousProgress(reports.Add), CancellationToken.None);

        reports.Should().NotBeEmpty().And.OnlyContain(report => report.Stage == ExportStage.Archive);
        reports.Last().Should().Be(new ReportGenerationProgress(2, 2, "b.txt", ExportStage.Archive));
    }

    [Fact]
    public void The_root_folder_is_named_after_the_scan_root()
    {
        ZipArchiveExporter.GetRootFolderName(Path.Combine(_testDirectory, "My Project") + Path.DirectorySeparatorChar).Should().Be("My Project");
        ZipArchiveExporter.GetRootFolderName(Path.Combine(_testDirectory, "проект")).Should().Be("проект");
        ZipArchiveExporter.GetRootFolderName(Path.GetPathRoot(_testDirectory)!).Should().Be(OperatingSystem.IsWindows() ? Path.GetPathRoot(_testDirectory)![..1] : "root");
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private ReportGenerationRequest Request(CollectionPlan plan, long maxFileSizeBytes = long.MaxValue, bool createManifest = false)
    {
        return new ReportGenerationRequest(_root, "Archive", "None", string.Empty, false, false, plan, maxFileSizeBytes, CreateManifest: createManifest);
    }

    private static CollectionPlan Plan(params CollectionPlanItem[] items)
    {
        return new CollectionPlan(items, new Dictionary<string, int>());
    }

    private string FullPath(string relativePath)
    {
        return Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    private CollectionPlanItem Text(string relativePath, string content, CollectionMode mode = CollectionMode.Full, string? reason = null)
    {
        return File(relativePath, new UTF8Encoding(false).GetBytes(content), mode, reason);
    }

    private CollectionPlanItem File(string relativePath, byte[] content, CollectionMode mode = CollectionMode.Full, string? reason = null)
    {
        var path = FullPath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllBytes(path, content);
        // The size the inventory saw; a test may let the file grow afterwards.
        return new CollectionPlanItem(path, relativePath, mode, Math.Min(content.Length, 5), reason);
    }

    private static byte[] Read(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    [Flags]
    private enum ZipFlags : ushort
    {
        None = 0,
        Utf8Names = 0x0800
    }

    /// <summary>The general-purpose flags of each entry, from the central directory.</summary>
    private static Dictionary<string, ZipFlags> ReadCentralDirectoryFlags(string archivePath)
    {
        var bytes = System.IO.File.ReadAllBytes(archivePath);
        var end = bytes.Length - 22;
        while (BitConverter.ToUInt32(bytes, end) != 0x06054b50)
        {
            end--;
        }

        var count = BitConverter.ToUInt16(bytes, end + 10);
        var offset = (int)BitConverter.ToUInt32(bytes, end + 16);
        var flags = new Dictionary<string, ZipFlags>();
        for (var index = 0; index < count; index++)
        {
            BitConverter.ToUInt32(bytes, offset).Should().Be(0x02014b50u);
            var entryFlags = (ZipFlags)BitConverter.ToUInt16(bytes, offset + 8);
            var nameLength = BitConverter.ToUInt16(bytes, offset + 28);
            var extraLength = BitConverter.ToUInt16(bytes, offset + 30);
            var commentLength = BitConverter.ToUInt16(bytes, offset + 32);
            var name = (entryFlags & ZipFlags.Utf8Names) != 0
                ? Encoding.UTF8.GetString(bytes, offset + 46, nameLength)
                : Encoding.Latin1.GetString(bytes, offset + 46, nameLength);
            flags[name] = entryFlags;
            offset += 46 + nameLength + extraLength + commentLength;
        }

        return flags;
    }

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset Now { get; } = now;
    }

    private sealed class SynchronousProgress(Action<ReportGenerationProgress> report) : IProgress<ReportGenerationProgress>
    {
        public void Report(ReportGenerationProgress value) => report(value);
    }
}

/// <summary>A file far larger than the copy buffer is archived without being loaded into memory.</summary>
[Collection(PerformanceTestGroup.Name)]
public sealed class ZipArchiveLargeFileTests : IDisposable
{
    private const int FileSizeBytes = 128 * 1024 * 1024;
    private const long AllocationLimitBytes = 16L * 1024 * 1024;
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "zip-large-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void A_large_file_is_streamed_into_the_archive()
    {
        var root = Path.Combine(_testDirectory, "project");
        var path = Path.Combine(root, "data", "big.log");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string expectedHash;
        using (var file = new FileStream(path, FileMode.Create, FileAccess.Write))
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            var line = Encoding.ASCII.GetBytes("2026-12-18 14:30:00.000 INFO Request handled in 12 ms\n");
            var block = Enumerable.Range(0, 1 << 20).Select(index => line[index % line.Length]).ToArray();
            for (var written = 0; written < FileSizeBytes; written += block.Length)
            {
                file.Write(block);
                hash.AppendData(block);
            }

            expectedHash = Convert.ToHexString(hash.GetHashAndReset());
        }

        var appPaths = new AppPaths(Path.Combine(_testDirectory, "app", "FilesCollector.exe"), Path.Combine(_testDirectory, "local"));
        var exporter = new ZipArchiveExporter(appPaths, new SystemClock(), new MarkdownReportWriter(appPaths, new SystemClock(), Array.Empty<ISignatureExtractor>()));
        var plan = new CollectionPlan([new CollectionPlanItem(path, "data/big.log", CollectionMode.Full, FileSizeBytes, null)], new Dictionary<string, int>());
        var request = new ReportGenerationRequest(root, "Large", "None", string.Empty, false, false, plan);

        // The export runs on this thread, so the allocations of this thread are the export's.
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var result = exporter.Export(request, false, null, CancellationToken.None);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        allocated.Should().BeLessThan(AllocationLimitBytes, "the file is copied through a fixed buffer, not loaded");
        result.TotalBytes.Should().Be(FileSizeBytes);
        using var archive = ZipFile.OpenRead(result.ArchivePath);
        var entry = archive.GetEntry("project/data/big.log")!;
        entry.Length.Should().Be(FileSizeBytes);
        using var stream = entry.Open();
        Convert.ToHexString(SHA256.HashData(stream)).Should().Be(expectedHash);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }
}
