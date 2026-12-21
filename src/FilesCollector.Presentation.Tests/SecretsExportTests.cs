using FilesCollector.Core.Inventory;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Tests;
using FilesCollector.Presentation.Services;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// Step 21: every export first checks the files it would read for secrets and asks whether
/// to leave them out, export them anyway, or cancel.
/// </summary>
public sealed class SecretsExportTests : IDisposable
{
    private const string KeyFile = "config/deploy.txt";
    private static readonly string PrivateKey = "-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1rZXktdjEAAAAA" + new string('Q', 30) + "\n-----END OPENSSH PRIVATE KEY-----\n";

    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    [Fact]
    public void Cancel_exports_nothing_and_says_why()
    {
        using var host = CreateHost();

        Run(host, host.ViewModel.Export.GenerateReportCommand);

        var (findings, excludeAddsRules) = host.Dialogs.SecretQuestions.Should().ContainSingle().Subject;
        excludeAddsRules.Should().BeTrue("a main-window export can give the files a rule");
        findings.Should().ContainSingle().Which.Should().Match<FilesCollector.Core.Secrets.SecretFinding>(finding =>
            finding.RelativePath == KeyFile && finding.Matches.Single().RuleId == "private_key" && finding.Matches.Single().LineNumber == 1);
        OutputFiles(host).Should().BeEmpty();
        host.ViewModel.Export.GenerationStatus.Should().Be("Export canceled: 1 file(s) may hold secrets.");
    }

    [Fact]
    public void Continue_exports_the_file_and_is_not_asked_again_until_it_changes()
    {
        using var host = CreateHost();
        host.Dialogs.SecretsAnswer = _ => SecretsDecision.Continue;

        Run(host, host.ViewModel.Export.GenerateReportCommand);

        File.ReadAllText(host.ViewModel.Export.LastOutputPath!).Should().Contain("BEGIN OPENSSH PRIVATE KEY");
        Run(host, host.ViewModel.Export.CopyReportToClipboardCommand);
        host.Dialogs.SecretQuestions.Should().ContainSingle("the file was exported anyway once and did not change");
        host.Clipboard.Text.Should().Contain("BEGIN OPENSSH PRIVATE KEY");

        var keyPath = Path.Combine(host.ProjectRoot, "config", "deploy.txt");
        File.AppendAllText(keyPath, "# rotated\n");
        File.SetLastWriteTimeUtc(keyPath, DateTime.UtcNow.AddMinutes(1));
        host.Dialogs.SecretsAnswer = _ => SecretsDecision.Cancel;
        Run(host, host.ViewModel.Export.GenerateReportCommand);

        host.Dialogs.SecretQuestions.Should().HaveCount(2, "a changed file is asked about again");
    }

    [Fact]
    public void Exclude_leaves_the_file_out_and_gives_it_a_rule()
    {
        using var host = CreateHost();
        host.Dialogs.SecretsAnswer = _ => SecretsDecision.ExcludeAndContinue;

        Run(host, host.ViewModel.Export.GenerateReportCommand);

        var report = File.ReadAllText(host.ViewModel.Export.LastOutputPath!);
        report.Should().NotContain("BEGIN OPENSSH PRIVATE KEY").And.Contain("class Program");
        host.WaitForPlan();
        host.PlanService.TryGetItem(KeyFile, out var item).Should().BeTrue();
        item!.Mode.Should().Be(CollectionMode.Excluded);
        host.Session.Rules.Rules.Should().ContainSingle(rule => rule.RelativePath == KeyFile && rule.Mode == CollectionMode.Excluded && rule.Kind == PathRuleKind.File);
        host.ViewModel.Presets.IsDirty.Should().BeTrue("the rule is a change of the preset, saved only on request");
        host.ViewModel.StatusText.Should().Contain("1 file(s) that may hold secrets were excluded");

        Run(host, host.ViewModel.Export.GenerateReportCommand);
        host.Dialogs.SecretQuestions.Should().ContainSingle("the excluded file is no longer part of an export");
    }

    [Fact]
    public void The_archive_and_the_pdf_are_checked_too()
    {
        using var host = CreateHost();

        Run(host, host.ViewModel.Export.ExportArchiveCommand);
        Run(host, host.ViewModel.Export.ExportPdfCommand);

        host.Dialogs.SecretQuestions.Should().HaveCount(2);
        OutputFiles(host).Should().BeEmpty();
    }

    [Fact]
    public void With_the_setting_off_nothing_is_checked()
    {
        using var host = CreateHost();
        host.ViewModel.Settings.CheckSecretsBeforeExport.Should().BeTrue("the check is on by default");

        host.ViewModel.Settings.CheckSecretsBeforeExport = false;
        Run(host, host.ViewModel.Export.GenerateReportCommand);

        host.Dialogs.SecretQuestions.Should().BeEmpty();
        File.ReadAllText(host.ViewModel.Export.LastOutputPath!).Should().Contain("BEGIN OPENSSH PRIVATE KEY");
        host.ViewModel.Presets.IsDirty.Should().BeFalse("the setting is global, not part of the preset");
    }

    [Fact]
    public void A_quick_report_leaves_the_file_out_without_a_rule()
    {
        using var host = CreateHost();
        host.Dialogs.SecretsAnswer = _ => SecretsDecision.ExcludeAndContinue;
        var quick = host.ViewModel.QuickReport;
        quick.Delay = TimeSpan.Zero;
        host.ViewModel.OpenQuickReportCommand.Execute(null);
        quick.Text = $"{KeyFile}\nsrc/Program.cs";
        host.RunPostedCallbacksUntil(() => !quick.IsValidating);

        Run(host, quick.CreateReportCommand);

        host.Dialogs.SecretQuestions.Should().ContainSingle().Which.ExcludeAddsRules.Should().BeFalse("a quick report has no rules");
        File.ReadAllText(host.ViewModel.Export.LastOutputPath!).Should().NotContain("BEGIN OPENSSH PRIVATE KEY").And.Contain("class Program");
        host.Session.Rules.Rules.Should().BeEmpty();
        host.ViewModel.Presets.IsDirty.Should().BeFalse();
    }

    [Fact]
    public void A_quick_report_pdf_is_checked_for_secrets_too()
    {
        using var host = CreateHost();
        host.Dialogs.SecretsAnswer = _ => SecretsDecision.ExcludeAndContinue;
        var quick = host.ViewModel.QuickReport;
        quick.Delay = TimeSpan.Zero;
        host.ViewModel.OpenQuickReportCommand.Execute(null);
        quick.Text = $"{KeyFile}\nsrc/Program.cs";
        host.RunPostedCallbacksUntil(() => !quick.IsValidating);

        Run(host, quick.ExportPdfCommand);

        host.Dialogs.SecretQuestions.Should().ContainSingle();
        var text = string.Join("\n", new PdfTestReader(File.ReadAllBytes(host.ViewModel.Export.LastOutputPath!)).ReadLines());
        text.Should().NotContain("BEGIN OPENSSH PRIVATE KEY").And.Contain("class Program");
    }

    private ViewModelTestHost CreateHost()
    {
        return new ViewModelTestHost(_testDirectory, root =>
        {
            var files = new[] { ("src/Program.cs", "class Program { }\n"), (KeyFile, PrivateKey) };
            var entries = files.Select(file =>
            {
                var fullPath = Path.Combine(root, file.Item1.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, file.Item2);
                return new FileInventoryEntry(fullPath, file.Item1, Path.GetExtension(file.Item1), file.Item2.Length, false, false, true, null);
            }).ToList();
            return new ViewModelTestHost.StubInventoryStore(new FileInventorySnapshot
            {
                RootPath = root,
                Files = entries,
                ExtensionCounts = entries.GroupBy(entry => entry.Extension).ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase)
            });
        });
    }

    private static string[] OutputFiles(ViewModelTestHost host)
    {
        return Directory.Exists(host.AppPaths.OutputsDirectory) ? Directory.GetFiles(host.AppPaths.OutputsDirectory) : [];
    }

    private static void Run(ViewModelTestHost host, CommunityToolkit.Mvvm.Input.IAsyncRelayCommand command)
    {
        host.WaitForPlan();
        command.CanExecute(null).Should().BeTrue();
        command.Execute(null);
        host.RunPostedCallbacksUntil(() => !command.IsRunning);
    }
}
