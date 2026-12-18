using FilesCollector.Presentation.Services;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>Regression tests for B4 (opening reports), B5 (preset import) and B7 (closing).</summary>
public sealed class MainWindowViewModelStabilityTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Opening_a_deleted_history_report_drops_the_entry_instead_of_opening_it()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var reportPath = CreateReport(host, "2026.09.25_18.00.00_Default.md");
        host.ViewModel.History.RefreshCommand.Execute(null);
        var item = host.ViewModel.History.Items.Should().ContainSingle().Which;
        File.Delete(reportPath);

        host.ViewModel.History.OpenReportCommand.Execute(item);

        host.Shell.Opened.Should().BeEmpty();
        host.ViewModel.History.Items.Should().BeEmpty();
        host.ViewModel.StatusText.Should().Contain("no longer exists");
    }

    [Fact]
    public void Opening_an_existing_history_report_requests_the_shell()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var reportPath = CreateReport(host, "2026.09.25_18.00.00_Default.md");
        host.ViewModel.History.RefreshCommand.Execute(null);

        host.ViewModel.History.OpenReportCommand.Execute(host.ViewModel.History.Items.Single());

        host.Shell.Opened.Should().Equal(reportPath);
        host.Dialogs.Messages.Should().BeEmpty();
    }

    [Fact]
    public void A_report_the_shell_cannot_open_is_reported_instead_of_crashing()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var reportPath = CreateReport(host, "2026.09.25_18.00.00_Default.md");
        host.ViewModel.History.RefreshCommand.Execute(null);
        host.Shell.Error = "No application is associated with the specified file.";

        host.ViewModel.History.OpenReportCommand.Execute(host.ViewModel.History.Items.Single());

        var message = host.Dialogs.Messages.Should().ContainSingle().Which;
        message.Message.Should().Contain(reportPath).And.Contain("No application is associated");
    }

    [Fact]
    public void Copying_a_report_path_uses_the_clipboard_and_survives_a_busy_clipboard()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var reportPath = CreateReport(host, "2026.09.25_18.00.00_Default.md");
        host.ViewModel.History.RefreshCommand.Execute(null);
        var item = host.ViewModel.History.Items.Single();

        host.ViewModel.History.CopyReportPathCommand.Execute(item);
        host.Clipboard.Text.Should().Be(reportPath);
        host.ViewModel.StatusText.Should().StartWith("Path copied");

        host.Clipboard.IsAvailable = false;
        host.ViewModel.History.CopyReportPathCommand.Execute(item);
        host.RunPostedCallbacksUntil(() => !host.ViewModel.History.CopyReportPathCommand.IsRunning);
        host.ViewModel.StatusText.Should().Contain("clipboard is in use");
    }

    [Fact]
    public void Importing_a_file_with_null_values_reports_every_problem_and_keeps_running()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var presetCount = host.ViewModel.Presets.Items.Count;
        SelectImportFile(host, """
            {
              "$schema": "files-collector-preset-v1",
              "name": "Broken",
              "scan": { "includePatterns": null },
              "extensions": [ { "extension": null } ]
            }
            """);

        var act = () => host.ViewModel.Presets.ImportCommand.Execute(null);

        act.Should().NotThrow();
        var error = host.Dialogs.Messages.Should().ContainSingle().Which;
        error.Title.Should().Be("Preset import failed");
        error.Message.Should().Contain("$.scan.includePatterns").And.Contain("$.extensions[0].extension");
        host.ViewModel.Presets.Items.Should().HaveCount(presetCount);
        host.ViewModel.StatusText.Should().StartWith("Preset import failed");
    }

    [Fact]
    public void Importing_a_preset_with_a_taken_name_adds_a_suffix()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        SelectImportFile(host, """{ "$schema": "files-collector-preset-v1", "name": "Default", "extensions": [ { "extension": "PNG", "mode": "listed" } ] }""");

        host.ViewModel.Presets.ImportCommand.Execute(null);

        host.ViewModel.Presets.ActiveName.Should().Be("Default (2)");
        host.PresetRepository.GetAll().Single(preset => preset.Name == "Default (2)")
            .ExtensionRules.Should().ContainSingle().Which.Extension.Should().Be(".png");
    }

    [Fact]
    public void Closing_without_changes_does_not_ask()
    {
        using var host = new ViewModelTestHost(_testDirectory);

        host.ViewModel.ConfirmShutdown().Should().BeTrue();
        host.Dialogs.Questions.Should().BeEmpty();
    }

    [Theory]
    [InlineData(UnsavedChangesDecision.Cancel, false)]
    [InlineData(UnsavedChangesDecision.Discard, true)]
    [InlineData(UnsavedChangesDecision.Save, true)]
    public void Closing_with_unsaved_preset_changes_follows_the_user_decision(UnsavedChangesDecision decision, bool expected)
    {
        using var host = new ViewModelTestHost(_testDirectory);
        host.ViewModel.Filters.IncludeHidden = true;
        host.ViewModel.Presets.IsDirty.Should().BeTrue();
        host.Dialogs.SaveChangesAnswer = _ => decision;

        host.ViewModel.ConfirmShutdown().Should().Be(expected);

        host.Dialogs.Questions.Should().ContainSingle().Which.Message.Should().Be("Save changes to preset 'Default'?");
        var saved = host.PresetRepository.GetAll().Single(preset => preset.Name == "Default");
        saved.ScanOptions.IncludeHidden.Should().Be(decision == UnsavedChangesDecision.Save);
    }

    [Fact]
    public void Closing_with_unsaved_prefix_changes_can_be_cancelled()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var prefixes = host.ViewModel.PrefixPresets;
        host.PrefixDialogs.PromptAnswer = _ => "Review";
        prefixes.NewCommand.Execute(null);
        prefixes.Content = "Unsaved instructions";
        prefixes.IsDirty.Should().BeTrue();
        host.PrefixDialogs.SaveChangesAnswer = _ => UnsavedChangesDecision.Cancel;
        host.Dialogs.SaveChangesAnswer = _ => UnsavedChangesDecision.Save;

        host.ViewModel.ConfirmShutdown().Should().BeFalse();
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private static string CreateReport(ViewModelTestHost host, string fileName)
    {
        Directory.CreateDirectory(host.AppPaths.OutputsDirectory);
        var path = Path.Combine(host.AppPaths.OutputsDirectory, fileName);
        File.WriteAllText(path, "# Files Collector report\n");
        return path;
    }

    private void SelectImportFile(ViewModelTestHost host, string json)
    {
        var path = Path.Combine(_testDirectory, "import.preset.json");
        File.WriteAllText(path, json);
        host.FilePicker.FileToOpen = path;
    }
}
