using FilesCollector.Core.Rules;
using FilesCollector.Extractors;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>"Signatures: include private members": a setting of the preset that reaches the report.</summary>
public sealed class SignatureOptionTests : IDisposable
{
    private const string Source = "public class Program\n{\n    private int _count;\n    public void Run() { _count++; }\n}\n";

    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void The_option_belongs_to_the_preset()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var filters = host.ViewModel.Filters;
        filters.SignaturesIncludePrivateMembers.Should().BeFalse("private members are left out by default");

        filters.SignaturesIncludePrivateMembers = true;

        host.ViewModel.Presets.IsDirty.Should().BeTrue();
        host.ViewModel.Presets.SaveCommand.Execute(null);
        host.ViewModel.Presets.IsDirty.Should().BeFalse();
        host.PresetRepository.Get(host.Session.ActivePreset.Id)!.ScanOptions.SignaturesIncludePrivateMembers.Should().BeTrue();

        filters.SignaturesIncludePrivateMembers = false;
        host.ViewModel.Presets.IsDirty.Should().BeTrue("the saved preset shows private members");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_report_and_the_quick_report_show_private_members_as_the_preset_says(bool includePrivate)
    {
        using var host = new ViewModelTestHost(_testDirectory, signatureExtractors: [new CSharpSignatureExtractor()]);
        File.WriteAllText(Path.Combine(host.ProjectRoot, "src", "Program.cs"), Source);
        host.ViewModel.Tree.ApplyMode([new RuleTarget("src/Program.cs", false)], CollectionMode.Signatures);
        host.ViewModel.Filters.SignaturesIncludePrivateMembers = includePrivate;
        host.WaitForPlan();

        var export = host.ViewModel.Export;
        export.GenerateReportCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !export.IsGeneratingReport);
        var report = File.ReadAllText(export.LastOutputPath!);

        report.Should().Contain("public void Run();").And.NotContain("_count++");
        report.Contains("private int _count;", StringComparison.Ordinal).Should().Be(includePrivate);

        var quick = host.ViewModel.QuickReport;
        quick.Delay = TimeSpan.Zero;
        host.ViewModel.OpenQuickReportCommand.Execute(null);
        quick.Text = "src/Program.cs";
        quick.IsSignaturesMode = true;
        host.RunPostedCallbacksUntil(() => !quick.IsValidating);
        quick.CopyToClipboardCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !quick.CopyToClipboardCommand.IsRunning);

        host.Clipboard.Text.Should().Contain("public void Run();");
        host.Clipboard.Text!.Contains("private int _count;", StringComparison.Ordinal).Should().Be(includePrivate);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }
}
