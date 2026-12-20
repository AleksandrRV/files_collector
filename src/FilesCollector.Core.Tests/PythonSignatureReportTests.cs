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

/// <summary>Python signatures in a report: the outline in a python block, the private-members option, stubs (.pyi), empty and broken files in the index.</summary>
public sealed class PythonSignatureReportTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_report_shows_the_outline_and_the_private_members_option_decides(bool includePrivate)
    {
        var report = Write(
            new SignatureOptions(includePrivate),
            ("service.py", "import os\r\n\r\nclass Service:\r\n    def __init__(self):\r\n        self.cache = {}\r\n\r\n    def _load(self):\r\n        return os.getcwd()\r\n"));

        report.Should().Contain("```python\nimport os\n\nclass Service:\n    def __init__(self): ...\n").And.NotContain("os.getcwd()");
        report.Contains("    def _load(self): ...", StringComparison.Ordinal).Should().Be(includePrivate);
        report.Should().Contain(PythonSignatureExtractor.ExtractorId);
    }

    [Fact]
    public void Stubs_scripts_and_broken_files_are_shown_with_their_outcome()
    {
        var report = Write(
            SignatureOptions.Default,
            ("api.pyi", "def get(key: str) -> bytes: ...\n"),
            ("script.py", "print('hi')\n"),
            ("broken.py", "def ok(): ...\ns = 'unterminated\n"));

        report.Should().Contain("```python\ndef get(key: str) -> bytes: ...\n");
        report.Should().Contain("| `script.py` | Listed |").And.Contain("reason: signature_empty");
        report.Should().MatchRegex(@"\| `broken\.py` \| Signatures \| \d+ \| signature_syntax_warning \|").And.Contain("def ok(): ...");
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
        var writer = new MarkdownReportWriter(appPaths, new SystemClock(), [new PythonSignatureExtractor()]);

        var result = writer.Write(
            new ReportGenerationRequest(root, "Signatures", "None", string.Empty, false, true, new CollectionPlan(items, new Dictionary<string, int>())) { Signatures = options },
            null,
            CancellationToken.None);

        return File.ReadAllText(result.ReportPath!).ReplaceLineEndings("\n");
    }
}
