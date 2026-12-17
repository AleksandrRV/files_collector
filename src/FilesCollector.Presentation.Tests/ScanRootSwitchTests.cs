using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// Regression tests for B8: after the scan root changes, no plan of the previous root may
/// survive, otherwise "Create report" writes the old root's files under the new name.
/// </summary>
public sealed class ScanRootSwitchTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Selecting_the_application_directory_drops_the_plan_of_the_previous_root()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        viewModel.ScanRoot.Should().Be(host.ProjectRoot);
        viewModel.Export.GenerateReportCommand.CanExecute(null).Should().BeTrue("the project root has an inventory");
        viewModel.Plan.FullCount.Should().Be(1);

        viewModel.SetRoot(host.ApplicationDirectory);

        viewModel.ScanRoot.Should().Be(host.ApplicationDirectory);
        viewModel.Export.GenerateReportCommand.CanExecute(null).Should().BeFalse();
        viewModel.RefreshInventoryCommand.CanExecute(null).Should().BeFalse();
        viewModel.Plan.FullCount.Should().Be(0);
        viewModel.Plan.PreviewText.Should().Contain("Plan is not available.");
        host.Inventory.LoadedRoots.Should().NotContain(host.ApplicationDirectory);
    }

    [Theory]
    [InlineData("outputs")]
    [InlineData("outputs/app-data/presets")]
    public void A_subfolder_of_the_program_cannot_be_the_root(string subfolder)
    {
        // Audit item 18: "files-collector\outputs" could be chosen and earlier reports collected.
        using var host = new ViewModelTestHost(_testDirectory);
        var folder = Path.GetFullPath(Path.Combine(host.ApplicationDirectory, subfolder));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "2026.12.01_report.md"), "an earlier report");

        host.ViewModel.SetRoot(folder);

        host.ViewModel.StatusText.Should().Contain("cannot be scanned");
        host.ViewModel.Tree.RootNodes.Should().BeEmpty();
        host.ViewModel.Plan.FullCount.Should().Be(0);
        host.ViewModel.Export.GenerateReportCommand.CanExecute(null).Should().BeFalse();
        host.ViewModel.RefreshInventoryCommand.CanExecute(null).Should().BeFalse();
        host.Inventory.LoadedRoots.Should().NotContain(folder);
    }

    [Fact]
    public void The_data_folder_of_the_program_cannot_be_the_root()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var cache = Directory.CreateDirectory(host.AppPaths.CacheDirectory).FullName;

        host.ViewModel.SetRoot(cache);

        host.ViewModel.StatusText.Should().Contain("cannot be scanned");
        host.ViewModel.Export.GenerateReportCommand.CanExecute(null).Should().BeFalse();
        host.Inventory.LoadedRoots.Should().NotContain(cache);
    }

    [Fact]
    public void Switching_to_a_root_without_an_inventory_cache_drops_the_previous_plan()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var otherRoot = Path.Combine(_testDirectory, "other");
        Directory.CreateDirectory(otherRoot);
        host.ViewModel.Export.GenerateReportCommand.CanExecute(null).Should().BeTrue();

        host.ViewModel.SetRoot(otherRoot);

        host.ViewModel.Export.GenerateReportCommand.CanExecute(null).Should().BeFalse("the other root has no inventory yet");
        host.ViewModel.Plan.FullCount.Should().Be(0);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }
}
