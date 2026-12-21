using FilesCollector.Core.Presets;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.Presets;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// Step 21: no default scan root — the first run asks for a folder; risky folders are opened
/// only after a warning; recent folders; a folder dropped onto the window; the recommended
/// exclusions of new presets.
/// </summary>
public sealed class FirstRunAndRootsTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    [Fact]
    public void A_new_installation_opens_no_folder_and_shows_the_first_run_panel()
    {
        using var host = new ViewModelTestHost(_testDirectory, openProjectRoot: false);
        var viewModel = host.ViewModel;

        viewModel.HasScanRoot.Should().BeFalse("the folder above the program is no longer opened by itself (audit item 10)");
        viewModel.IsFirstRunPanelVisible.Should().BeTrue();
        viewModel.ScanRoot.Should().BeEmpty();
        viewModel.StatusText.Should().Be("Choose the folder to collect.");
        viewModel.Tree.RootNodes.Should().BeEmpty();
        host.Inventory.RefreshedRoots.Should().BeEmpty("nothing is read before a folder is chosen");
        viewModel.Export.GenerateReportCommand.CanExecute(null).Should().BeFalse();
        viewModel.RecentRoots.Should().BeEmpty();
        viewModel.HasRecentRoots.Should().BeFalse();
        viewModel.Filters.ExcludePatternsText.Split(Environment.NewLine).Should().Equal(RecommendedExclusions.Patterns, "a new installation starts with the recommended exclusions");
        viewModel.Presets.IsDirty.Should().BeFalse();
        viewModel.SuggestedRoot.Should().Be(host.ProjectRoot, "the program folder lies inside the project");

        viewModel.OpenSuggestedRootCommand.Execute(null);

        viewModel.ScanRoot.Should().Be(host.ProjectRoot);
        host.Dialogs.Questions.Should().BeEmpty();
    }

    [Fact]
    public void A_chosen_folder_opens_and_stays_among_the_recent_folders_after_a_restart()
    {
        using (var host = new ViewModelTestHost(_testDirectory, openProjectRoot: false))
        {
            host.FilePicker.Folder = host.ProjectRoot;

            host.ViewModel.RequestRootChangeCommand.Execute(null);
            host.WaitForPlan();

            host.ViewModel.ScanRoot.Should().Be(host.ProjectRoot);
            host.ViewModel.IsFirstRunPanelVisible.Should().BeFalse();
            host.ViewModel.RecentRoots.Should().Equal(host.ProjectRoot);
            host.ViewModel.Tree.RootNodes.Should().ContainSingle();
            host.Dialogs.Questions.Should().BeEmpty("a project folder is opened without a question");
        }

        using var restarted = new ViewModelTestHost(_testDirectory, openProjectRoot: false);
        restarted.ViewModel.IsFirstRunPanelVisible.Should().BeTrue("the preset was not saved with the folder");
        restarted.ViewModel.RecentRoots.Should().Equal(restarted.ProjectRoot);

        restarted.ViewModel.OpenRecentRootCommand.Execute(restarted.ProjectRoot);

        restarted.ViewModel.ScanRoot.Should().Be(restarted.ProjectRoot);
    }

    [Fact]
    public void A_risky_folder_is_opened_only_after_the_user_agrees()
    {
        var projectRoot = Path.GetFullPath(Path.Combine(_testDirectory, "project"));
        var other = Directory.CreateDirectory(Path.Combine(_testDirectory, "other")).FullName;
        // The project stands in for the user folder.
        using var host = new ViewModelTestHost(
            _testDirectory,
            openProjectRoot: false,
            scanRootProvider: new ScanRootProvider(new AppPaths(Path.Combine(projectRoot, "files-collector", "FilesCollector.exe"), Path.Combine(_testDirectory, "local")), projectRoot, other));

        host.ViewModel.SuggestedRoot.Should().BeNull("the folder that contains the program is the user folder here");
        host.ViewModel.OpenSuggestedRootCommand.CanExecute(null).Should().BeFalse();
        host.ViewModel.OpenRoot(host.ProjectRoot).Should().BeFalse();

        var question = host.Dialogs.Questions.Should().ContainSingle().Subject;
        question.Title.Should().Be("Large or private folder");
        question.Message.Should().Contain("your user folder").And.Contain("Open this folder anyway?").And.Contain("one project");
        host.ViewModel.HasScanRoot.Should().BeFalse();
        host.ViewModel.StatusText.Should().Be("The folder was not opened.");
        host.ViewModel.RecentRoots.Should().BeEmpty();

        host.Dialogs.ConfirmAnswer = (_, _) => true;
        host.ViewModel.OpenDroppedPaths([other]);
        host.ViewModel.ScanRoot.Should().Be(other, "Downloads (here: other) was dropped and agreed to");
        host.Dialogs.Questions.Should().HaveCount(2);
        host.Dialogs.Questions[1].Message.Should().Contain("Downloads");

        host.ViewModel.OpenRoot(host.ProjectRoot).Should().BeTrue();
        host.ViewModel.RefreshCommand.Execute(null);
        host.ViewModel.OpenRoot(host.ProjectRoot).Should().BeTrue();
        host.Dialogs.Questions.Should().HaveCount(3, "the folder already open is not asked about again");
    }

    [Fact]
    public void Exactly_one_dropped_folder_can_be_opened()
    {
        using var host = new ViewModelTestHost(_testDirectory, openProjectRoot: false);
        var file = Path.Combine(host.ProjectRoot, "src", "Program.cs");
        var otherFolder = Directory.CreateDirectory(Path.Combine(_testDirectory, "second")).FullName;

        MainWindowViewModel.CanOpenDroppedPaths([host.ProjectRoot]).Should().BeTrue();
        MainWindowViewModel.CanOpenDroppedPaths([file]).Should().BeFalse("a file is not a folder to scan");
        MainWindowViewModel.CanOpenDroppedPaths([host.ProjectRoot, otherFolder]).Should().BeFalse("one folder at a time");
        MainWindowViewModel.CanOpenDroppedPaths([]).Should().BeFalse();
        MainWindowViewModel.CanOpenDroppedPaths(null).Should().BeFalse();
        MainWindowViewModel.CanOpenDroppedPaths([Path.Combine(_testDirectory, "missing")]).Should().BeFalse();

        host.ViewModel.OpenDroppedPaths([file]);
        host.ViewModel.HasScanRoot.Should().BeFalse();
        host.ViewModel.StatusText.Should().Be("Drop one folder onto the window to collect it.");

        host.ViewModel.OpenDroppedPaths([host.ProjectRoot]);
        host.ViewModel.ScanRoot.Should().Be(host.ProjectRoot);
    }

    [Fact]
    public void Recent_folders_keep_the_latest_ten_drop_missing_ones_and_can_be_cleared()
    {
        using var host = new ViewModelTestHost(_testDirectory, openProjectRoot: false);
        var folders = Enumerable.Range(0, 11).Select(index => Directory.CreateDirectory(Path.Combine(_testDirectory, "roots", $"project{index:D2}")).FullName).ToList();

        foreach (var folder in folders)
        {
            host.ViewModel.OpenRoot(folder).Should().BeTrue();
        }

        host.ViewModel.RecentRoots.Should().Equal(folders.AsEnumerable().Reverse().Take(10), "the latest first, at most ten");
        host.ViewModel.OpenRecentRootCommand.Execute(folders[5]);
        host.ViewModel.RecentRoots[0].Should().Be(folders[5]);
        host.ViewModel.RecentRoots.Should().HaveCount(10).And.OnlyHaveUniqueItems();

        Directory.Delete(folders[7]);
        host.ViewModel.OpenRecentRootCommand.Execute(folders[7]);
        host.ViewModel.RecentRoots.Should().NotContain(folders[7], "a folder that is gone leaves the list");
        host.ViewModel.ScanRoot.Should().Be(folders[5]);
        host.ViewModel.StatusText.Should().Be($"The folder does not exist: {folders[7]}");

        host.ViewModel.ClearRecentRootsCommand.CanExecute(null).Should().BeTrue();
        host.ViewModel.ClearRecentRootsCommand.Execute(null);
        host.ViewModel.RecentRoots.Should().BeEmpty();
        host.ViewModel.ClearRecentRootsCommand.CanExecute(null).Should().BeFalse();
        new FilesCollector.Infrastructure.Settings.JsonAppSessionStore(host.AppPaths).GetRecentRoots().Should().BeEmpty("the cleared list is stored");
    }

    [Fact]
    public void A_preset_whose_folder_is_gone_shows_the_first_run_panel_and_says_so()
    {
        var projectRoot = Path.GetFullPath(Path.Combine(_testDirectory, "project"));
        var appPaths = new AppPaths(Path.Combine(projectRoot, "files-collector", "FilesCollector.exe"), Path.Combine(_testDirectory, "local"));
        var preset = PresetDefaults.CreateDefault(DateTimeOffset.Now);
        var gone = Path.Combine(_testDirectory, "moved-away");
        preset.ScanRootPath = gone;
        new JsonPresetRepository(appPaths, NullLogger<JsonPresetRepository>.Instance).Save(preset);

        using var host = new ViewModelTestHost(_testDirectory, openProjectRoot: false);

        host.ViewModel.IsFirstRunPanelVisible.Should().BeTrue();
        host.ViewModel.StatusText.Should().Be($"The folder of the preset no longer exists: {gone}. Choose the folder to collect.");
        host.Inventory.RefreshedRoots.Should().BeEmpty();
    }

    [Fact]
    public void Reset_to_recommended_names_the_patterns_of_the_user_before_removing_them()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var filters = host.ViewModel.Filters;
        filters.ExcludePatternsState.Should().StartWith("Changed", "the test preset has no exclude patterns");

        // Nothing of the user's own: no question.
        filters.ResetExcludePatternsToRecommendedCommand.Execute(null);
        host.Dialogs.Questions.Should().BeEmpty();
        filters.ExcludePatternsText.Should().Be(string.Join(Environment.NewLine, RecommendedExclusions.Patterns));
        filters.ExcludePatternsState.Should().StartWith("The recommended exclusions");

        filters.ExcludePatternsText += Environment.NewLine + "*.log" + Environment.NewLine + "tmp/**";
        filters.ResetExcludePatternsToRecommendedCommand.Execute(null);
        host.Dialogs.Questions.Should().ContainSingle().Which.Message.Should().Contain("*.log").And.Contain("tmp/**");
        filters.ExcludePatternsText.Should().Contain("*.log", "the user said no");

        host.Dialogs.ConfirmAnswer = (_, _) => true;
        filters.ResetExcludePatternsToRecommendedCommand.Execute(null);
        filters.ExcludePatternsText.Should().Be(string.Join(Environment.NewLine, RecommendedExclusions.Patterns));
        host.WaitForPlan();
        host.ViewModel.Presets.IsDirty.Should().BeTrue();
    }

    [Fact]
    public void A_new_preset_starts_with_the_recommended_exclusions()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        host.Dialogs.PromptAnswer = _ => "Second";

        host.ViewModel.Presets.NewCommand.Execute(null);

        host.ViewModel.Presets.ActiveName.Should().Be("Second");
        host.ViewModel.Filters.ExcludePatternsText.Should().Be(string.Join(Environment.NewLine, RecommendedExclusions.Patterns));
        host.ViewModel.ScanRoot.Should().Be(host.ProjectRoot, "a new preset keeps the open folder");
    }
}
