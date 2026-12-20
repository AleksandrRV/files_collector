using FilesCollector.Core.Planning;
using FilesCollector.Core.Reporting;
using FilesCollector.Core.Rules;
using FilesCollector.Extractors;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.Reporting;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>Signatures of JSON and YAML in a report: the outline in a text block (it is no longer JSON or YAML); the full content keeps its language.</summary>
public sealed class StructuredDataReportTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Signatures_are_a_text_block_and_full_content_keeps_its_language()
    {
        var report = Write(
            ("ci.yml", CollectionMode.Signatures, "jobs:\r\n  build:\r\n    steps:\r\n      - uses: actions/checkout@v4\r\n      - run: dotnet test\r\n"),
            ("tsconfig.jsonc", CollectionMode.Signatures, "{\n  // comment\n  \"strict\": true,\n}\n"),
            ("compose.yaml", CollectionMode.Full, "services:\n  web:\n    image: nginx\n"));

        report.Should().Contain("extractor: yaml-structure-v2").And.Contain("extractor: json-structure-v2");
        report.Should().Contain("```text\njobs {}\n  build {}\n    steps []\n      [item] {}\n        uses? : string\n        run? : string\n```");
        report.Should().Contain("```text\nstrict : boolean\n```");
        report.Should().Contain("```yaml\nservices:\n  web:\n    image: nginx\n```").And.NotContain("actions/checkout");
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private string Write(params (string Name, CollectionMode Mode, string Content)[] files)
    {
        var root = Path.Combine(_testDirectory, "source");
        Directory.CreateDirectory(root);
        var items = files.Select(file =>
        {
            var path = Path.Combine(root, file.Name);
            File.WriteAllText(path, file.Content);
            return new CollectionPlanItem(path, file.Name, file.Mode, file.Content.Length, null);
        }).ToList();
        var appPaths = new AppPaths(Path.Combine(_testDirectory, "files-collector", "FilesCollector.exe"), _testDirectory);
        var writer = new MarkdownReportWriter(appPaths, new SystemClock(), [new StructuredDataSignatureExtractor()]);

        var result = writer.Write(
            new ReportGenerationRequest(root, "Signatures", "None", string.Empty, false, true, new CollectionPlan(items, new Dictionary<string, int>())),
            null,
            CancellationToken.None);

        return File.ReadAllText(result.ReportPath!).ReplaceLineEndings("\n");
    }
}
