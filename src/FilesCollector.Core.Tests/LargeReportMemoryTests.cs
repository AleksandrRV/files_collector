using System.Text;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Reporting;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Signatures;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.Reporting;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace FilesCollector.Core.Tests;

/// <summary>
/// A report of more than 200 MB is created with bounded memory: the writer keeps only the
/// metadata of the files, not their content.
/// </summary>
/// <remarks>
/// The live managed heap is measured (after a full collection) every time progress is
/// reported, including after the last file, where a writer that keeps the rendered files
/// in memory would hold the whole report (about 400 MB as UTF-16 strings). Runs alone, so
/// other tests do not allocate on the same heap meanwhile.
/// </remarks>
[Collection(PerformanceTestGroup.Name)]
public sealed class LargeReportMemoryTests : IDisposable
{
    private const int FileCount = 200;
    private const int FileSizeBytes = 1024 * 1024;
    private const long MemoryLimitBytes = 48L * 1024 * 1024;

    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "large-" + Guid.NewGuid().ToString("N"));
    private readonly ITestOutputHelper _output;

    public LargeReportMemoryTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void A_report_larger_than_200_MB_is_created_with_bounded_memory()
    {
        // One 1 MiB source file under 200 paths: the plan does not care, the disk does.
        var sourcePath = Path.Combine(_testDirectory, "project", "source.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
        File.WriteAllBytes(sourcePath, CreateText(FileSizeBytes));
        var items = Enumerable.Range(0, FileCount)
            .Select(index => new CollectionPlanItem(sourcePath, $"part-{index:D3}/source.txt", CollectionMode.Full, FileSizeBytes, null))
            .ToArray();
        var plan = new CollectionPlan(items, new Dictionary<string, int>());
        var appPaths = new AppPaths(Path.Combine(_testDirectory, "app", "FilesCollector.exe"), Path.Combine(_testDirectory, "local"));
        var writer = new MarkdownReportWriter(appPaths, new SystemClock(), Array.Empty<ISignatureExtractor>());
        // The manifest is on: the incremental hash of the report and the file hashes are part of the path.
        var request = new ReportGenerationRequest(Path.GetDirectoryName(sourcePath)!, "Large", "None", string.Empty, false, true, plan, CreateManifest: true);

        var baseline = GC.GetTotalMemory(forceFullCollection: true);
        var peak = 0L;
        var samples = 0;
        var progress = new SynchronousProgress(_ =>
        {
            peak = Math.Max(peak, GC.GetTotalMemory(forceFullCollection: true) - baseline);
            samples++;
        });

        var result = writer.Write(request, progress, CancellationToken.None);
        peak = Math.Max(peak, GC.GetTotalMemory(forceFullCollection: true) - baseline);

        var reportSize = new FileInfo(result.ReportPath!).Length;
        _output.WriteLine($"Report: {reportSize / 1024 / 1024} MiB, peak live heap above baseline: {peak / 1024 / 1024.0:F1} MiB over {samples} samples.");
        reportSize.Should().BeGreaterThan(200_000_000);
        result.FullCount.Should().Be(FileCount);
        File.Exists(result.ManifestPath).Should().BeTrue();
        samples.Should().BeGreaterThanOrEqualTo(2, "the first and the last file are always reported");
        peak.Should().BeLessThan(MemoryLimitBytes, "only the metadata of the files may stay in memory");
        Directory.GetFiles(appPaths.CacheDirectory).Should().BeEmpty("the temporary body is deleted");
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    /// <summary>ASCII lines of code-like text, exactly <paramref name="size"/> bytes.</summary>
    private static byte[] CreateText(int size)
    {
        var builder = new StringBuilder(size + 100);
        var line = 0;
        while (builder.Length < size)
        {
            builder.Append("    public int Value").Append(line++).Append(" { get; set; } // padding text\n");
        }

        return Encoding.ASCII.GetBytes(builder.ToString(0, size - 1) + "\n");
    }

    private sealed class SynchronousProgress(Action<ReportGenerationProgress> report) : IProgress<ReportGenerationProgress>
    {
        public void Report(ReportGenerationProgress value) => report(value);
    }
}
