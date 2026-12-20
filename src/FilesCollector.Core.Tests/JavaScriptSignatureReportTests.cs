using FilesCollector.Core.Planning;
using FilesCollector.Core.Reporting;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Signatures;
using FilesCollector.Extractors;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.Reporting;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>JavaScript and TypeScript signatures in a report: the outline replaces the body, the option reaches the extractor, the outcome shows in the index.</summary>
public sealed class JavaScriptSignatureReportTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_report_shows_the_outline_and_the_private_members_option_decides(bool includePrivate)
    {
        var report = Write(
            new SignatureOptions(includePrivate),
            ("service.ts", "import { Http } from './http';\r\nexport class Service {\r\n  private cache = new Map();\r\n  load(id: string) { return this.cache.get(id); }\r\n}\r\n"));

        report.Should().Contain("export class Service {").And.Contain("  load(id: string)").And.NotContain("this.cache.get");
        report.Contains("private cache = new Map()", StringComparison.Ordinal).Should().Be(includePrivate);
        report.Should().Contain(JavaScriptTypeScriptSignatureExtractor.ExtractorId);
    }

    [Fact]
    public void A_script_without_declarations_is_listed_and_a_broken_file_carries_a_warning()
    {
        var report = Write(
            SignatureOptions.Default,
            ("script.js", "console.log('hi');\n"),
            ("broken.jsx", "export function ok() {}\nconst s = \"unterminated\n"));

        report.Should().Contain("| `script.js` | Listed |").And.Contain("reason: signature_empty");
        report.Should().MatchRegex(@"\| `broken\.jsx` \| Signatures \| \d+ \| signature_syntax_warning \|").And.Contain("export function ok()");
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private string Write(SignatureOptions options, params (string Name, string Content)[] files)
    {
        var root = Path.Combine(_testDirectory, "source");
        Directory.CreateDirectory(root);
        var items = files.Select(file =>
        {
            var path = Path.Combine(root, file.Name);
            File.WriteAllText(path, file.Content);
            return new CollectionPlanItem(path, file.Name, CollectionMode.Signatures, file.Content.Length, null);
        }).ToList();
        var appPaths = new AppPaths(Path.Combine(_testDirectory, "files-collector", "FilesCollector.exe"), _testDirectory);
        var writer = new MarkdownReportWriter(appPaths, new SystemClock(), [new JavaScriptTypeScriptSignatureExtractor()]);

        var result = writer.Write(
            new ReportGenerationRequest(root, "Signatures", "None", string.Empty, false, true, new CollectionPlan(items, new Dictionary<string, int>())) { Signatures = options },
            null,
            CancellationToken.None);

        return File.ReadAllText(result.ReportPath!);
    }
}
