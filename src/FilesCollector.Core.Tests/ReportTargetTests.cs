using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Reporting;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Signatures;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.Reporting;
using FilesCollector.Infrastructure.Reporting.Targets;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>
/// The export targets (file, ZIP, text) and the optional manifest: the same report goes
/// into each target, nothing but the <c>.md</c> is written by default, and a canceled or
/// failed report leaves nothing behind.
/// </summary>
public sealed class ReportTargetTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 10, 15, 30, TimeSpan.FromHours(3));
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "targets-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _appPaths;
    private readonly MarkdownReportWriter _writer;
    private readonly CollectionPlan _plan;

    public ReportTargetTests()
    {
        _appPaths = new AppPaths(Path.Combine(_testDirectory, "app", "FilesCollector.exe"), Path.Combine(_testDirectory, "local"));
        _writer = new MarkdownReportWriter(_appPaths, new FixedClock(Now), Array.Empty<ISignatureExtractor>());
        var root = Path.Combine(_testDirectory, "project");
        _plan = new CollectionPlan(
        [
            Item(root, "src/App.cs", "public sealed class App { }\r\n"),
            Item(root, "README.md", "# Привет\n\n```sh\nrun\n```\n"),
            new CollectionPlanItem(Path.Combine(root, "big.log"), "big.log", CollectionMode.Listed, 10, ReasonCodes.SizeLimit),
            new CollectionPlanItem(Path.Combine(root, "bin/out.dll"), "bin/out.dll", CollectionMode.Excluded, 3, ReasonCodes.ExcludedPattern)
        ],
        new Dictionary<string, int>());
    }

    [Fact]
    public void By_default_only_the_report_is_written_to_the_outputs_folder()
    {
        var result = _writer.Write(Request(), null, CancellationToken.None);

        result.ManifestPath.Should().BeNull();
        Directory.GetFiles(_appPaths.OutputsDirectory).Select(Path.GetFileName)
            .Should().Equal("2026.12.18_10.15.30_Targets.md");
        result.ReportPath.Should().Be(Path.Combine(_appPaths.OutputsDirectory, result.ReportFileName));
    }

    [Fact]
    public void The_manifest_describes_the_report_and_its_hash_matches_the_bytes_written()
    {
        var result = _writer.Write(Request(createManifest: true), null, CancellationToken.None);

        result.ManifestPath.Should().Be(Path.Combine(_appPaths.OutputsDirectory, "2026.12.18_10.15.30_Targets.manifest.json"));
        using var manifest = JsonDocument.Parse(File.ReadAllText(result.ManifestPath!));
        var expectedHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(result.ReportPath!))).ToLowerInvariant();
        manifest.RootElement.GetProperty("ReportSha256").GetString().Should().Be(expectedHash);
        manifest.RootElement.GetProperty("ReportFileName").GetString().Should().Be(result.ReportFileName);
        manifest.RootElement.GetProperty("Files").GetArrayLength().Should().Be(4, "excluded items are listed too");
        manifest.RootElement.GetProperty("CreatedAt").GetDateTimeOffset().Should().Be(Now);
    }

    [Fact]
    public void A_name_that_is_taken_gets_a_suffix_for_the_report_and_its_manifest()
    {
        var first = _writer.Write(Request(createManifest: true), null, CancellationToken.None);
        var second = _writer.Write(Request(createManifest: true), null, CancellationToken.None);
        var third = _writer.Write(Request(), null, CancellationToken.None);

        first.ReportFileName.Should().Be("2026.12.18_10.15.30_Targets.md");
        second.ReportFileName.Should().Be("2026.12.18_10.15.30_Targets_01.md");
        Path.GetFileName(second.ManifestPath).Should().Be("2026.12.18_10.15.30_Targets_01.manifest.json");
        third.ReportFileName.Should().Be("2026.12.18_10.15.30_Targets_02.md");
        Directory.GetFiles(_appPaths.OutputsDirectory).Should().HaveCount(5);
    }

    [Fact]
    public void A_manifest_left_without_its_report_is_not_overwritten()
    {
        Directory.CreateDirectory(_appPaths.OutputsDirectory);
        var orphan = Path.Combine(_appPaths.OutputsDirectory, "2026.12.18_10.15.30_Targets.manifest.json");
        File.WriteAllText(orphan, "{}");

        var result = _writer.Write(Request(createManifest: true), null, CancellationToken.None);

        result.ReportFileName.Should().Be("2026.12.18_10.15.30_Targets_01.md");
        File.ReadAllText(orphan).Should().Be("{}");
    }

    [Fact]
    public void Every_target_receives_the_same_report()
    {
        var fileResult = _writer.Write(Request(createManifest: true), null, CancellationToken.None);
        var fileReport = File.ReadAllBytes(fileResult.ReportPath!);

        using var textTarget = new TextReportTarget();
        var textResult = _writer.Write(Request(createManifest: true), textTarget, null, CancellationToken.None);

        var zipPath = Path.Combine(_testDirectory, "export", "report.zip");
        using (var zipTarget = new ZipReportTarget(zipPath, Now))
        {
            _writer.Write(Request(createManifest: true), zipTarget, null, CancellationToken.None);
        }

        Encoding.UTF8.GetBytes(textTarget.Text).Should().Equal(fileReport);
        textResult.ReportPath.Should().BeNull();
        textResult.ManifestPath.Should().BeNull("a text report has no manifest, even when the setting is on");
        textResult.ReportFileName.Should().Be("2026.12.18_10.15.30_Targets.md");
        using var archive = ZipFile.OpenRead(zipPath);
        archive.Entries.Select(entry => entry.FullName).Should().Equal("2026.12.18_10.15.30_Targets.md", "2026.12.18_10.15.30_Targets.manifest.json");
        ReadEntry(archive, "2026.12.18_10.15.30_Targets.md").Should().Equal(fileReport);
        // ZIP keeps the local clock time (2-second resolution) without the offset.
        archive.Entries.Should().OnlyContain(entry => entry.LastWriteTime.DateTime == Now.DateTime);
        using var manifest = JsonDocument.Parse(ReadEntry(archive, "2026.12.18_10.15.30_Targets.manifest.json"));
        manifest.RootElement.GetProperty("ReportSha256").GetString().Should().Be(Convert.ToHexString(SHA256.HashData(fileReport)).ToLowerInvariant());
    }

    [Fact]
    public void The_zip_target_replaces_an_existing_archive_and_leaves_no_temporary_file()
    {
        var zipPath = Path.Combine(_testDirectory, "export", "report.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
        File.WriteAllText(zipPath, "old");

        ReportGenerationResult result;
        using (var target = new ZipReportTarget(zipPath))
        {
            result = _writer.Write(Request(), target, null, CancellationToken.None);
        }

        result.ReportPath.Should().Be(zipPath);
        result.ManifestPath.Should().BeNull();
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            archive.Entries.Should().ContainSingle().Which.FullName.Should().Be(result.ReportFileName);
        }

        Directory.GetFiles(Path.GetDirectoryName(zipPath)!).Should().Equal(zipPath);
        OutputFiles().Should().BeEmpty("the archive is the only output");
    }

    [Fact]
    public void A_canceled_report_leaves_nothing_behind()
    {
        using var cancellation = new CancellationTokenSource();
        var progress = new SynchronousProgress(_ => cancellation.Cancel());

        var write = () => _writer.Write(Request(createManifest: true), progress, cancellation.Token);

        write.Should().Throw<OperationCanceledException>();
        OutputFiles().Should().BeEmpty();
        Directory.GetFiles(_appPaths.CacheDirectory).Should().BeEmpty("the temporary body is deleted");
    }

    [Fact]
    public void A_target_that_fails_while_the_report_is_written_leaves_nothing_behind()
    {
        var zipPath = Path.Combine(_testDirectory, "export", "report.zip");
        using (var target = new FailingTarget(new ZipReportTarget(zipPath)))
        {
            var write = () => _writer.Write(Request(createManifest: true), target, null, CancellationToken.None);
            write.Should().Throw<IOException>().WithMessage("Disk full*");
        }

        Directory.GetFiles(Path.GetDirectoryName(zipPath)!).Should().BeEmpty();
        Directory.GetFiles(_appPaths.CacheDirectory).Should().BeEmpty();

        using (var target = new FailingTarget(new FileReportTarget(_appPaths.OutputsDirectory)))
        {
            var write = () => _writer.Write(Request(createManifest: true), target, null, CancellationToken.None);
            write.Should().Throw<IOException>();
        }

        OutputFiles().Should().BeEmpty();
    }

    [Fact]
    public void A_target_that_is_not_committed_removes_what_it_has_written()
    {
        using (var target = new FileReportTarget(_appPaths.OutputsDirectory))
        {
            using (var stream = target.OpenReport("draft"))
            {
                stream.Write("# draft\n"u8);
            }

            target.AddManifest("{}\n"u8);
        }

        OutputFiles().Should().BeEmpty();
    }

    [Fact]
    public void Leftovers_of_an_interrupted_run_are_removed_when_the_writer_starts()
    {
        Directory.CreateDirectory(_appPaths.OutputsDirectory);
        Directory.CreateDirectory(_appPaths.CacheDirectory);
        var report = Path.Combine(_appPaths.OutputsDirectory, "kept.md");
        File.WriteAllText(report, "# kept\n");
        File.WriteAllText(Path.Combine(_appPaths.OutputsDirectory, "partial.md.tmp"), "x");
        File.WriteAllText(Path.Combine(_appPaths.CacheDirectory, "report-body-0123.tmp"), "x");
        var inventoryCache = Path.Combine(_appPaths.CacheDirectory, "inventory.tmp");
        File.WriteAllText(inventoryCache, "x");

        _ = new MarkdownReportWriter(_appPaths, new FixedClock(Now), Array.Empty<ISignatureExtractor>());

        Directory.GetFiles(_appPaths.OutputsDirectory).Should().Equal(report);
        Directory.GetFiles(_appPaths.CacheDirectory).Should().ContainSingle()
            .Which.Should().Be(inventoryCache, "only report bodies are removed from the cache");
    }

    [Fact]
    public void Progress_is_throttled_but_the_first_and_the_last_file_are_always_reported()
    {
        var root = Path.Combine(_testDirectory, "many");
        var items = Enumerable.Range(0, 400).Select(index => Item(root, $"f{index:D3}.txt", "x\n")).ToArray();
        var plan = new CollectionPlan(items, new Dictionary<string, int>());
        var reports = new List<ReportGenerationProgress>();
        var started = DateTime.UtcNow;

        _writer.Write(Request(plan: plan), new SynchronousProgress(reports.Add), CancellationToken.None);

        var elapsed = DateTime.UtcNow - started;
        reports.First().Should().Be(new ReportGenerationProgress(1, 400, "f000.txt"));
        reports.Last().Should().Be(new ReportGenerationProgress(400, 400, "f399.txt"));
        reports.Count.Should().BeLessThanOrEqualTo(2 + (int)(elapsed / MarkdownReportWriter.ProgressInterval));
    }

    [Fact]
    public void The_target_factory_creates_each_kind_of_target()
    {
        var factory = new ReportTargetFactory(_appPaths);

        using var file = factory.CreateOutputsFileTarget();
        using var zip = factory.CreateZipTarget(Path.Combine(_testDirectory, "a.zip"));
        using var text = factory.CreateTextTarget();

        file.Should().BeOfType<FileReportTarget>().Which.SupportsManifest.Should().BeTrue();
        zip.Should().BeOfType<ZipReportTarget>().Which.SupportsManifest.Should().BeTrue();
        text.Should().BeOfType<TextReportTarget>().Which.SupportsManifest.Should().BeFalse();
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private ReportGenerationRequest Request(bool createManifest = false, CollectionPlan? plan = null)
    {
        return new ReportGenerationRequest(Path.Combine(_testDirectory, "project"), "Targets", "None", "Prefix.", false, true, plan ?? _plan, CreateManifest: createManifest);
    }

    private string[] OutputFiles()
    {
        return Directory.Exists(_appPaths.OutputsDirectory) ? Directory.GetFiles(_appPaths.OutputsDirectory) : [];
    }

    private static CollectionPlanItem Item(string root, string relativePath, string content)
    {
        var path = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return new CollectionPlanItem(path, relativePath, CollectionMode.Full, new FileInfo(path).Length, null);
    }

    private static byte[] ReadEntry(ZipArchive archive, string name)
    {
        using var stream = archive.GetEntry(name)!.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset Now { get; } = now;
    }

    /// <summary>Calls back on the writer thread, unlike <see cref="Progress{T}"/>.</summary>
    private sealed class SynchronousProgress(Action<ReportGenerationProgress> report) : IProgress<ReportGenerationProgress>
    {
        public void Report(ReportGenerationProgress value) => report(value);
    }

    /// <summary>A target whose report stream fails after the first bytes, like a full disk.</summary>
    private sealed class FailingTarget(IReportTarget inner) : IReportTarget
    {
        public bool SupportsManifest => inner.SupportsManifest;

        public string ReportFileName => inner.ReportFileName;

        public Stream OpenReport(string baseName) => new FailingStream(inner.OpenReport(baseName));

        public void AddManifest(ReadOnlySpan<byte> utf8Json) => inner.AddManifest(utf8Json);

        public ReportTargetResult Commit() => inner.Commit();

        public void Dispose() => inner.Dispose();
    }

    private sealed class FailingStream(Stream inner) : Stream
    {
        private long _written;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (_written > 0)
            {
                throw new IOException("Disk full.");
            }

            _written += count;
            inner.Write(buffer, offset, Math.Min(count, 16));
        }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
