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

/// <summary>C# signatures in a report: the preset's private-members option reaches the extractor, and the outcome shows in the index.</summary>
public sealed class CSharpSignatureReportTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_private_members_option_of_the_request_decides_what_the_signatures_show(bool includePrivate)
    {
        var report = Write(new SignatureOptions(includePrivate), ("Service.cs", "public class Service\r\n{\r\n    private int _count;\r\n    public void Run() { _count++; }\r\n}\r\n"));

        report.Should().Contain("public void Run();").And.NotContain("_count++");
        report.Contains("private int _count;", StringComparison.Ordinal).Should().Be(includePrivate);
        report.Should().Contain("csharp-roslyn-v2");
    }

    [Fact]
    public void A_file_without_visible_declarations_is_listed_and_a_broken_one_carries_a_warning()
    {
        var report = Write(
            SignatureOptions.Default,
            ("Program.cs", "Console.WriteLine(\"Hi\");\n"),
            ("Broken.cs", "public class Broken { public void Run(int x { }\n"));

        report.Should().Contain("| `Program.cs` | Listed |").And.Contain("reason: signature_empty");
        // The signatures of the broken file are in the report; the index tells they may be incomplete.
        report.Should().MatchRegex(@"\| `Broken\.cs` \| Signatures \| \d+ \| signature_syntax_warning \|").And.Contain("public class Broken");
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
        var writer = new MarkdownReportWriter(appPaths, new SystemClock(), [new CSharpSignatureExtractor()]);

        var result = writer.Write(
            new ReportGenerationRequest(root, "Signatures", "None", string.Empty, false, true, new CollectionPlan(items, new Dictionary<string, int>())) { Signatures = options },
            null,
            CancellationToken.None);

        return File.ReadAllText(result.ReportPath!);
    }
}
