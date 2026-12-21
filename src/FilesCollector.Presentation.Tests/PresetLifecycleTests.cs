using FilesCollector.Core.Presets;
using FilesCollector.Presentation.Localization;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// The buttons of the "Preset" and "Prefix" panels: Save as, Rename, Delete, Discard, Export,
/// and what the user sees when a file operation fails.
/// </summary>
public sealed class PresetLifecycleTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Save_as_stores_the_current_settings_under_a_new_name_and_leaves_the_original_as_it_was()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var presets = host.ViewModel.Presets;
        host.ViewModel.Filters.IncludeHidden = true;
        presets.IsDirty.Should().BeTrue();
        host.Dialogs.PromptAnswer = _ => "Second";

        presets.SaveAsCommand.Execute(null);

        presets.ActiveName.Should().Be("Second");
        presets.IsDirty.Should().BeFalse("the new preset holds the changes");
        presets.Items.Select(item => item.Name).Should().BeEquivalentTo("Default", "Second");
        host.ViewModel.StatusText.Should().Be(UiText.PresetSavedAs("Second"));
        var stored = host.PresetRepository.GetAll();
        stored.Single(preset => preset.Name == "Second").ScanOptions.IncludeHidden.Should().BeTrue();
        stored.Single(preset => preset.Id == PresetDefaults.DefaultPresetId).ScanOptions.IncludeHidden.Should().BeFalse("the original keeps its saved settings");
    }

    [Fact]
    public void A_preset_can_be_renamed_and_deleted_but_the_default_preset_cannot()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var presets = host.ViewModel.Presets;
        presets.RenameCommand.CanExecute(null).Should().BeFalse("the default preset keeps its name");
        presets.DeleteCommand.CanExecute(null).Should().BeFalse("the default preset always exists");
        host.Dialogs.PromptAnswer = _ => "Work";
        presets.SaveAsCommand.Execute(null);

        host.Dialogs.PromptAnswer = _ => "Project";
        presets.RenameCommand.Execute(null);

        presets.ActiveName.Should().Be("Project");
        host.ViewModel.StatusText.Should().Be(UiText.PresetRenamed("Project"));
        host.PresetRepository.GetAll().Select(preset => preset.Name).Should().BeEquivalentTo("Default", "Project");

        host.Dialogs.PromptAnswer = _ => "Default";
        presets.RenameCommand.Execute(null);
        host.Dialogs.PromptErrors.Should().ContainSingle("the name is taken");
        presets.ActiveName.Should().Be("Project");

        host.Dialogs.ConfirmAnswer = (_, _) => false;
        presets.DeleteCommand.Execute(null);
        host.PresetRepository.GetAll().Should().HaveCount(2, "the deletion was not confirmed");
        host.Dialogs.Questions.Last().Message.Should().Contain("Project");

        host.Dialogs.ConfirmAnswer = (_, _) => true;
        presets.DeleteCommand.Execute(null);

        host.PresetRepository.GetAll().Select(preset => preset.Name).Should().Equal("Default");
        presets.Items.Select(item => item.Name).Should().Equal("Default");
        presets.ActiveName.Should().Be("Default");
        host.ViewModel.StatusText.Should().Be(UiText.PresetDeleted);
    }

    [Fact]
    public void Renaming_a_preset_that_another_copy_of_the_program_deleted_reports_it()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var presets = host.ViewModel.Presets;
        host.Dialogs.PromptAnswer = _ => "Shared";
        presets.SaveAsCommand.Execute(null);
        var id = host.Session.ActivePreset.Id;
        host.PresetRepository.Delete(id).Should().BeTrue();

        host.Dialogs.PromptAnswer = _ => "Renamed";
        presets.RenameCommand.Execute(null);

        host.ViewModel.StatusText.Should().Be(UiText.PresetNoLongerAvailableCannotRenamed);
        host.PresetRepository.Get(id).Should().BeNull("nothing is written back");
    }

    [Fact]
    public void Discard_returns_to_the_saved_preset()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var presets = host.ViewModel.Presets;
        host.ViewModel.Filters.IncludeHidden = true;
        host.ViewModel.Filters.ExcludePatternsText = "*.log";

        presets.DiscardCommand.Execute(null);

        presets.IsDirty.Should().BeFalse();
        host.ViewModel.Filters.IncludeHidden.Should().BeFalse();
        host.ViewModel.Filters.ExcludePatternsText.Should().BeEmpty();
        host.ViewModel.StatusText.Should().Be(UiText.UnsavedPresetChangesDiscarded);
    }

    [Fact]
    public void An_export_that_cannot_be_written_is_reported_and_a_cancelled_one_does_nothing()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var presets = host.ViewModel.Presets;
        var status = host.ViewModel.StatusText;

        host.FilePicker.FileToSave = null;
        presets.ExportCommand.Execute(null);
        host.ViewModel.StatusText.Should().Be(status, "the save dialog was cancelled");

        // A folder in place of the file: the file cannot be written.
        var target = Path.Combine(_testDirectory, "taken.preset.json");
        Directory.CreateDirectory(target);
        host.FilePicker.FileToSave = target;
        presets.ExportCommand.Execute(null);

        host.ViewModel.StatusText.Should().StartWith(UiText.PresetExportFailed(string.Empty).TrimEnd('.'));
    }

    [Fact]
    public void Prefix_presets_can_be_saved_as_renamed_discarded_and_deleted()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var prefixes = host.ViewModel.PrefixPresets;
        host.PrefixDialogs.PromptAnswer = _ => "Review";
        prefixes.NewCommand.Execute(null);
        prefixes.Content = "Please review.";
        prefixes.SaveCommand.Execute(null);

        host.PrefixDialogs.PromptAnswer = _ => "Audit";
        prefixes.SaveAsCommand.Execute(null);

        prefixes.SelectedName.Should().Be("Audit");
        prefixes.Content.Should().Be("Please review.", "Save as keeps the text");
        prefixes.Items.Select(item => item.Name).Should().Equal("Audit", "Review");

        host.PrefixDialogs.PromptAnswer = _ => "Security audit";
        prefixes.RenameCommand.Execute(null);
        prefixes.SelectedName.Should().Be("Security audit");
        prefixes.Items.Select(item => item.Name).Should().Equal("Review", "Security audit");

        prefixes.Content = "Changed.";
        prefixes.IsDirty.Should().BeTrue();
        prefixes.DiscardCommand.Execute(null);
        prefixes.Content.Should().Be("Please review.");
        prefixes.IsDirty.Should().BeFalse();

        host.PrefixDialogs.ConfirmAnswer = (_, _) => false;
        prefixes.DeleteCommand.Execute(null);
        prefixes.Items.Should().HaveCount(2, "the deletion was not confirmed");

        host.PrefixDialogs.ConfirmAnswer = (_, _) => true;
        prefixes.DeleteCommand.Execute(null);

        prefixes.Items.Select(item => item.Name).Should().Equal("Review");
        prefixes.SelectedName.Should().Be(UiText.NoPrefix);
        prefixes.Content.Should().BeEmpty();
        prefixes.DeleteCommand.CanExecute(null).Should().BeFalse("no prefix preset is chosen");
        prefixes.RenameCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public void A_prefix_preset_that_cannot_be_written_is_reported_and_not_shown()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var prefixes = host.ViewModel.PrefixPresets;
        // A file in place of the prefixes folder: nothing can be written there.
        if (Directory.Exists(host.AppPaths.PrefixesDirectory))
        {
            Directory.Delete(host.AppPaths.PrefixesDirectory, recursive: true);
        }

        File.WriteAllText(host.AppPaths.PrefixesDirectory, "not a folder");
        host.PrefixDialogs.PromptAnswer = _ => "Review";

        prefixes.NewCommand.Execute(null);

        host.PrefixDialogs.Messages.Should().ContainSingle().Which.Message.Should().StartWith(UiText.PrefixPresetOperationFailed(string.Empty).TrimEnd('.'));
        prefixes.Items.Should().BeEmpty();
        prefixes.SelectedName.Should().Be(UiText.NoPrefix);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, recursive: true);
        }
    }
}
