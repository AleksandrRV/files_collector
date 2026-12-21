using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FilesCollector.Presentation.Services;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>Regression tests for B9–B13, B15 and B16 on the view model.</summary>
public sealed class UiConsistencyTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Tree_shows_the_plan_outcome_and_marks_filter_decisions()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        var file = ExpandToProgramFile(viewModel);
        file.EffectiveMode.Should().Be(CollectionMode.Full);
        file.SourceDisplayText.Should().Be("Global");

        viewModel.Formats.Items.Single(item => item.Extension == ".cs").Enabled = false;
        host.WaitForPlan();

        file.EffectiveMode.Should().Be(CollectionMode.Excluded);
        file.RuleMode.Should().Be(CollectionMode.Full);
        file.PlanReason.Should().Be("extension_disabled");
        file.SourceDisplayText.Should().Be("Filter");
        viewModel.Plan.ExcludedCount.Should().Be(1);
    }

    [Fact]
    public void Default_mode_changes_the_plan_and_marks_the_preset_as_changed()
    {
        using var host = new ViewModelTestHost(_testDirectory);

        host.ViewModel.Formats.DefaultMode = CollectionMode.Listed;
        host.WaitForPlan();

        host.ViewModel.Plan.ListedCount.Should().Be(1);
        host.ViewModel.Plan.FullCount.Should().Be(0);
        host.ViewModel.Presets.IsDirty.Should().BeTrue();
        ExpandToProgramFile(host.ViewModel).EffectiveMode.Should().Be(CollectionMode.Listed);
    }

    [Fact]
    public void Export_contains_unsaved_path_rules_and_prefix_selection()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        viewModel.Tree.SelectedNode = ExpandToProgramFile(viewModel);
        viewModel.Tree.ApplyMode(CollectionMode.Signatures);
        viewModel.Formats.DefaultMode = CollectionMode.Listed;
        var exportPath = Path.Combine(_testDirectory, "export.preset.json");
        host.FilePicker.FileToSave = exportPath;

        viewModel.Presets.ExportCommand.Execute(null);

        var exported = PresetExportData.Deserialize(File.ReadAllText(exportPath));
        exported.DefaultMode.Should().Be(CollectionMode.Listed);
        exported.Paths.Should().ContainSingle().Which.Path.Should().Be("src/Program.cs");
    }

    [Fact]
    public void Rename_does_not_save_other_unsaved_changes()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        host.Dialogs.PromptAnswer = title => title == "New preset" ? "Work" : "Work renamed";
        viewModel.Presets.NewCommand.Execute(null);
        viewModel.Filters.IncludeHidden = true;
        viewModel.Presets.IsDirty.Should().BeTrue();

        viewModel.Presets.RenameCommand.Execute(null);

        viewModel.Presets.ActiveName.Should().Be("Work renamed");
        viewModel.Presets.IsDirty.Should().BeTrue("the filter change is still unsaved");
        var stored = host.PresetRepository.GetAll().Single(preset => preset.Name == "Work renamed");
        stored.ScanOptions.IncludeHidden.Should().BeFalse();
        viewModel.Presets.Items.Should().Contain(item => item.Name == "Work renamed");
    }

    [Theory]
    [InlineData(UnsavedChangesDecision.Cancel)]
    [InlineData(UnsavedChangesDecision.Discard)]
    public void Switching_to_a_preset_with_another_prefix_asks_about_prefix_changes_first(UnsavedChangesDecision decision)
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        var prefixes = viewModel.PrefixPresets;
        host.PrefixDialogs.PromptAnswer = _ => "Review";
        prefixes.NewCommand.Execute(null);
        viewModel.Presets.SaveCommand.Execute(null);
        var other = new Preset { Id = Guid.NewGuid(), Name = "Other", ScanRootPath = host.ProjectRoot };
        host.PresetRepository.Save(other);
        prefixes.Content = "Unsaved instructions";
        host.PrefixDialogs.SaveChangesAnswer = _ => decision;

        viewModel.Presets.SelectedId = other.Id;

        if (decision == UnsavedChangesDecision.Cancel)
        {
            viewModel.Presets.ActiveName.Should().Be("Default");
            viewModel.Presets.SelectedId.Should().NotBe(other.Id);
            prefixes.Content.Should().Be("Unsaved instructions");
        }
        else
        {
            viewModel.Presets.ActiveName.Should().Be("Other");
            prefixes.SelectedId.Should().BeNull();
            viewModel.Presets.IsDirty.Should().BeFalse();
        }
    }

    [Fact]
    public void Prefix_name_conflicts_are_reported()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var prefixes = host.ViewModel.PrefixPresets;
        host.PrefixDialogs.PromptAnswer = _ => "Review";
        prefixes.NewCommand.Execute(null);

        prefixes.NewCommand.Execute(null);

        // The dialog shows the reason under the name and cannot be confirmed with it.
        host.PrefixDialogs.PromptErrors.Should().ContainSingle().Which.Should().Contain("already exists");
        host.PrefixDialogs.Messages.Should().BeEmpty();
        prefixes.Items.Should().ContainSingle(item => item.Name == "Review");
    }

    [Fact]
    public void Enabling_follow_reparse_points_refreshes_the_inventory_with_links()
    {
        using var host = new ViewModelTestHost(_testDirectory);

        host.ViewModel.Filters.FollowReparsePoints = true;

        SpinWait.SpinUntil(() => host.Inventory.RefreshFollowArguments.Contains(true), TimeSpan.FromSeconds(5)).Should().BeTrue();
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private static FileTreeNode ExpandToProgramFile(MainWindowViewModel viewModel)
    {
        var root = viewModel.Tree.RootNodes.Single();
        var source = root.Children.Single(node => node.DisplayName == "src");
        viewModel.Tree.LoadChildren(source);
        return source.Children.Single(node => node.DisplayName == "Program.cs");
    }
}
