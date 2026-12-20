using System.Text;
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
/// What the clipboard export relies on: the file count read back from a report, the token
/// estimate, and the size limit of the text target.
/// </summary>
public sealed class ReportFormatTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "format-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void The_file_count_is_read_back_from_a_report_of_the_writer()
    {
        var root = Path.Combine(_testDirectory, "project");
        var plan = new CollectionPlan(
        [
            Item(root, "a.cs", "class A { }\n"),
            Item(root, "b.json", "{ \"x\": 1 }\n", CollectionMode.Signatures),
            Item(root, "c.txt", "c\n", CollectionMode.Listed),
            new CollectionPlanItem(Path.Combine(root, "d.bin"), "d.bin", CollectionMode.Excluded, 1, ReasonCodes.ExcludedPattern)
        ],
        new Dictionary<string, int>());
        // A prefix that looks like the metadata must not be taken for it.
        const string prefix = "Count:\n  full: 99\n  signatures: 99\n";
        using var target = new TextReportTarget();

        var result = CreateWriter().Write(new ReportGenerationRequest(root, "Format", "None", prefix, false, false, plan), target, null, CancellationToken.None);

        ReportFormat.TryReadFileCount(target.Text).Should().Be(3)
            .And.Be(result.FullCount + result.SignaturesCount + result.ListedCount);
        target.Text.Should().StartWith(ReportFormat.Marker + "\n");
    }

    [Theory]
    [InlineData("# Notes\n\nnot a report\n")]
    [InlineData("<!-- files-collector-report: 1 -->\n# Files Collector report\n\nno metadata\n")]
    [InlineData("<!-- files-collector-report: 1 -->\n# r\n\n## Report metadata\n\n```yaml\nincluded:\n  full: 1\n  listed: 2\n```\n")]
    [InlineData("<!-- files-collector-report: 1 -->\n# r\n\n## Report metadata\n\n```yaml\nincluded:\n  full: x\n  signatures: 0\n  listed: 2\n```\n")]
    [InlineData("<!-- files-collector-report: 1 -->\n# r\n\n## Report metadata\n\n```yaml\nincluded:\n  full: 1\n")]
    public void A_text_without_a_readable_metadata_block_has_no_file_count(string text)
    {
        ReportFormat.TryReadFileCount(text).Should().BeNull();
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(3, 1)]
    [InlineData(4000, 1000)]
    [InlineData(1_000_000, 250_000)]
    public void Tokens_are_estimated_at_four_bytes_each(long bytes, long tokens)
    {
        ReportFormat.EstimateTokens(bytes).Should().Be(tokens);
    }

    [Fact]
    public void The_text_target_accepts_a_report_exactly_at_its_limit()
    {
        var plan = new CollectionPlan([Item(Path.Combine(_testDirectory, "p"), "a.txt", "text\n")], new Dictionary<string, int>());
        var request = new ReportGenerationRequest(Path.Combine(_testDirectory, "p"), "Limit", "None", string.Empty, false, false, plan);
        using var unlimited = new TextReportTarget();
        CreateWriter().Write(request, unlimited, null, CancellationToken.None);
        var size = Encoding.UTF8.GetByteCount(unlimited.Text);

        using var exact = new TextReportTarget(size);
        CreateWriter().Write(request, exact, null, CancellationToken.None);
        exact.Text.Should().Be(unlimited.Text);

        using var smaller = new TextReportTarget(size - 1);
        var write = () => CreateWriter().Write(request, smaller, null, CancellationToken.None);
        write.Should().Throw<ReportTooLargeException>().Which.LimitBytes.Should().Be(size - 1);
    }

    [Fact]
    public void A_report_over_the_limit_of_its_target_is_abandoned_early()
    {
        var root = Path.Combine(_testDirectory, "many");
        var content = new string('x', 999) + "\n";
        var items = Enumerable.Range(0, 200).Select(index => Item(root, $"f{index:D3}.cnt", content, CollectionMode.Signatures)).ToArray();
        var plan = new CollectionPlan(items, new Dictionary<string, int>());
        var extractor = new CountingExtractor();
        var appPaths = new AppPaths(Path.Combine(_testDirectory, "app", "FilesCollector.exe"), Path.Combine(_testDirectory, "local"));
        var writer = new MarkdownReportWriter(appPaths, new SystemClock(), [extractor]);
        using var target = new TextReportTarget(10_000);

        var write = () => writer.Write(new ReportGenerationRequest(root, "Early", "None", string.Empty, false, false, plan), target, null, CancellationToken.None);

        write.Should().Throw<ReportTooLargeException>();
        extractor.Calls.Should().BeLessThanOrEqualTo(11, "the writer stops as soon as the content passes the limit, not after all 200 files");
        Directory.GetFiles(appPaths.CacheDirectory).Should().BeEmpty();
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private MarkdownReportWriter CreateWriter()
    {
        var appPaths = new AppPaths(Path.Combine(_testDirectory, "app", "FilesCollector.exe"), Path.Combine(_testDirectory, "local"));
        return new MarkdownReportWriter(appPaths, new FixedClock(), [new FilesCollector.Extractors.StructuredDataSignatureExtractor()]);
    }

    private static CollectionPlanItem Item(string root, string relativePath, string content, CollectionMode mode = CollectionMode.Full)
    {
        var path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return new CollectionPlanItem(path, relativePath, mode, new FileInfo(path).Length, null);
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset Now { get; } = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    }

    /// <summary>Signatures of ".cnt" files: the content itself; counts the files the writer got to.</summary>
    private sealed class CountingExtractor : ISignatureExtractor
    {
        public int Calls { get; private set; }

        public bool CanHandle(string extension) => extension == ".cnt";

        public SignatureExtractionResult Extract(string path, string source, SignatureOptions options)
        {
            Calls++;
            return new SignatureExtractionResult(true, source, "counting", null);
        }
    }
}
