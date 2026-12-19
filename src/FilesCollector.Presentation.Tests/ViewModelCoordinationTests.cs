using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// The parts of the main window keep each other in step: a change in one tab reaches the
/// plan, the tree, the statistics and the unsaved-changes marker.
/// </summary>
public sealed class ViewModelCoordinationTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void A_path_rule_changes_the_plan_and_the_dirty_state_and_resetting_it_restores_both()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        var source = viewModel.Tree.RootNodes.Single().Children.Single(node => node.DisplayName == "src");
        viewModel.Tree.SelectedNode = source;

        viewModel.Tree.ApplyMode(CollectionMode.Excluded);
        host.WaitForPlan();

        viewModel.Tree.RuleCount.Should().Be(1);
        viewModel.Plan.ExcludedCount.Should().Be(1);
        viewModel.Plan.FullCount.Should().Be(0);
        viewModel.Presets.IsDirty.Should().BeTrue();
        viewModel.Tree.ResetLocalRuleCommand.CanExecute(null).Should().BeTrue();

        viewModel.Tree.ResetLocalRuleCommand.Execute(null);
        host.WaitForPlan();

        viewModel.Tree.RuleCount.Should().Be(0);
        viewModel.Plan.FullCount.Should().Be(1);
        viewModel.Presets.IsDirty.Should().BeFalse("the working state equals the saved preset again");
        viewModel.StatusText.Should().StartWith("Local rule reset");
    }

    [Fact]
    public void Switching_presets_shows_the_new_preset_in_every_tab()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var preset = new Preset
        {
            Id = Guid.NewGuid(),
            Name = "Review",
            GlobalMode = CollectionMode.Listed,
            PathRules = [new PathRule("src", PathRuleKind.Directory, CollectionMode.Signatures)],
            ScanOptions = new ScanOptions { IncludeHidden = true, IncludePatterns = ["src/**"] },
            ScanRootPath = host.ProjectRoot
        };
        host.PresetRepository.Save(preset);
        var viewModel = host.ViewModel;

        viewModel.Presets.SelectedId = preset.Id;
        host.WaitForPlan();

        viewModel.Presets.ActiveName.Should().Be("Review");
        viewModel.Filters.IncludeHidden.Should().BeTrue();
        viewModel.Filters.IncludePatternsText.Should().Be("src/**");
        viewModel.Formats.DefaultMode.Should().Be(CollectionMode.Listed);
        viewModel.Tree.RuleCount.Should().Be(1);
        viewModel.Plan.SignaturesCount.Should().Be(1, "the folder rule applies to src/Program.cs");
        viewModel.Plan.PreviewText.Should().Contain("preset: Review");
        viewModel.Tree.RootNodes.Single().Children.Single(node => node.DisplayName == "src").HasLocalRule.Should().BeTrue();
        viewModel.Presets.IsDirty.Should().BeFalse();
    }

    [Fact]
    public void Discarding_changes_restores_every_tab()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        viewModel.Formats.DefaultMode = CollectionMode.Excluded;
        viewModel.Filters.IncludeHidden = true;
        host.WaitForPlan();
        viewModel.Presets.IsDirty.Should().BeTrue();
        viewModel.Plan.FullCount.Should().Be(0);

        viewModel.Presets.DiscardCommand.Execute(null);
        host.WaitForPlan();

        viewModel.Formats.DefaultMode.Should().Be(CollectionMode.Full);
        viewModel.Filters.IncludeHidden.Should().BeFalse();
        viewModel.Plan.FullCount.Should().Be(1);
        viewModel.Presets.IsDirty.Should().BeFalse();
    }

    [Fact]
    public void Exclude_patterns_are_applied_when_typing_pauses()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;

        viewModel.Filters.ExcludePatternsText = "*.c";
        viewModel.Filters.ExcludePatternsText = "*.cs";
        viewModel.Plan.ExcludedCount.Should().Be(0, "the patterns are applied only after a pause");

        host.RunPostedCallbacksUntil(() => viewModel.Plan.ExcludedCount == 1);

        viewModel.Plan.ExcludedByPatternsText.Should().Be("Excluded by patterns: 1 file(s)");
        viewModel.Presets.IsDirty.Should().BeTrue();
    }

    [Fact]
    public void A_gitignore_file_hides_folders_in_the_tree_and_the_plan()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        var gitIgnorePath = Path.Combine(host.ProjectRoot, "rules", "custom.gitignore");
        Directory.CreateDirectory(Path.GetDirectoryName(gitIgnorePath)!);
        File.WriteAllText(gitIgnorePath, "/src/\n");
        host.FilePicker.FileToOpen = gitIgnorePath;

        viewModel.Filters.ChooseGitIgnoreCommand.Execute(null);
        host.WaitForPlan();

        viewModel.Filters.GitIgnore.StatusText.Should().Be("Using: rules/custom.gitignore — 1 rule(s)");
        viewModel.Tree.RootNodes.Single().Children.Should().NotContain(node => node.DisplayName == "src");
        viewModel.Plan.FullCount.Should().Be(0);
        viewModel.Presets.IsDirty.Should().BeTrue();

        viewModel.Filters.RemoveGitIgnoreCommand.Execute(null);
        host.WaitForPlan();

        viewModel.Tree.RootNodes.Single().Children.Should().Contain(node => node.DisplayName == "src");
        viewModel.Plan.FullCount.Should().Be(1);
    }

    [Fact]
    public void Create_report_becomes_available_when_the_plan_appears()
    {
        using var host = new ViewModelTestHost(_testDirectory, waitForInventoryCache: false);
        var command = host.ViewModel.Export.GenerateReportCommand;
        command.CanExecute(null).Should().BeFalse("there is no inventory yet");
        var notifications = 0;
        command.CanExecuteChanged += (_, _) => notifications++;

        host.RunPostedCallbacksUntil(() => host.ViewModel.Plan.FullCount == 1);

        command.CanExecute(null).Should().BeTrue();
        notifications.Should().BePositive("the button asks again only when it is notified");
    }

    [Fact]
    public void The_preview_follows_a_renamed_preset()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        host.Dialogs.PromptAnswer = title => title == "New preset" ? "Work" : "Work renamed";
        viewModel.Presets.NewCommand.Execute(null);
        viewModel.Plan.PreviewText.Should().Contain("preset: Work");

        viewModel.Presets.RenameCommand.Execute(null);

        viewModel.Plan.PreviewText.Should().Contain("preset: Work renamed");
    }

    [Fact]
    public void Shutdown_can_be_called_again()
    {
        using var host = new ViewModelTestHost(_testDirectory);

        host.ViewModel.Shutdown();
        var again = () => host.ViewModel.Shutdown();

        again.Should().NotThrow();
    }

    [Fact]
    public void Every_scan_option_counts_as_an_unsaved_change()
    {
        // Guards the dirty state against a new option that is saved but never compared.
        var properties = typeof(ScanOptions).GetProperties().Where(property => property.CanWrite).ToArray();
        properties.Should().NotBeEmpty();
        foreach (var property in properties)
        {
            var preset = new Preset();
            if (property.Name == nameof(ScanOptions.GitIgnorePath))
            {
                // The path belongs to a chosen file; in the other modes it is not kept.
                preset.ScanOptions.GitIgnoreMode = GitIgnoreMode.Custom;
            }

            var saved = PresetWorkingState.Capture(preset, new RuleSet(), "C:\\Project", null);
            property.SetValue(preset.ScanOptions, ChangedValue(property.GetValue(preset.ScanOptions)));

            var current = PresetWorkingState.Capture(preset, new RuleSet(), "C:\\Project", null);

            current.IsEquivalentTo(saved).Should().BeFalse($"a changed {property.Name} must mark the preset as changed");
        }
    }

    private static object ChangedValue(object? value)
    {
        return value switch
        {
            bool flag => !flag,
            int number => number + 1,
            long number => number + 1,
            string text => text + "x",
            CollectionMode mode => mode == CollectionMode.Full ? CollectionMode.Excluded : CollectionMode.Full,
            GitIgnoreMode mode => mode == GitIgnoreMode.Auto ? GitIgnoreMode.Off : GitIgnoreMode.Auto,
            List<string> list => list.Append("*.x").ToList(),
            _ => throw new NotSupportedException($"Add a changed value for {value?.GetType().Name ?? "null"}.")
        };
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }
}
