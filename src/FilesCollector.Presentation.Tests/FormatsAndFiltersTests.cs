using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>The "Formats" rows are updated in place; numeric filters accept only values in range.</summary>
public sealed class FormatsAndFiltersTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Formats_rows_stay_the_same_objects_when_the_plan_changes()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var formats = host.ViewModel.Formats;
        var row = formats.Items.Single(item => item.Extension == ".cs");
        var notifications = new List<string?>();
        formats.Items.CollectionChanged += (_, e) => notifications.Add(e.Action.ToString());

        row.Mode = CollectionMode.Signatures;
        host.WaitForPlan();
        formats.DefaultMode = CollectionMode.Listed;
        host.WaitForPlan();

        formats.Items.Single(item => item.Extension == ".cs").Should().BeSameAs(row, "the grid keeps its row, focus and selection");
        notifications.Should().BeEmpty("no row was added or removed");
        row.Mode.Should().Be(CollectionMode.Signatures, "the extension rule keeps its mode");
        host.ViewModel.Plan.SignaturesCount.Should().Be(1);
    }

    [Fact]
    public void Formats_rows_follow_new_and_removed_extensions_in_order()
    {
        using var host = new ViewModelTestHost(_testDirectory, projectRoot => new ViewModelTestHost.StubInventoryStore(SnapshotWith(projectRoot, "src/Program.cs", "README.md", "build.ps1")));
        var formats = host.ViewModel.Formats;
        formats.Items.Select(item => item.Extension).Should().Equal(".cs", ".md", ".ps1");
        var rows = formats.Items.ToArray();
        var preset = new Preset
        {
            Id = Guid.NewGuid(),
            Name = "Headers",
            ExtensionRules = [new ExtensionRule(".h", false, CollectionMode.Full)],
            ScanRootPath = host.ProjectRoot
        };
        host.PresetRepository.Save(preset);

        host.ViewModel.Presets.SelectedId = preset.Id;
        host.WaitForPlan();

        formats.Items.Select(item => item.Extension).Should().Equal(".cs", ".h", ".md", ".ps1");
        formats.Items.Where(item => item.Extension != ".h").Should().Equal(rows);
        formats.Items.Single(item => item.Extension == ".h").Should().Match<ExtensionRuleItem>(item => item.Count == 0 && !item.Enabled);

        host.ViewModel.Presets.SelectedId = PresetDefaults.DefaultPresetId;
        host.WaitForPlan();

        formats.Items.Should().Equal(rows, "the rule-only row goes, the others stay");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(FiltersViewModel.MaxFileSizeKiBLimit + 1)]
    public void A_file_size_out_of_range_is_an_error_and_is_not_applied(int value)
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var filters = host.ViewModel.Filters;

        filters.MaxFileSizeKiB = value;

        filters.HasErrors.Should().BeTrue();
        filters.GetErrors(nameof(FiltersViewModel.MaxFileSizeKiB)).Should().ContainSingle();
        host.ViewModel.Presets.IsDirty.Should().BeFalse("the preset keeps its last valid value");

        filters.MaxFileSizeKiB = 64;

        filters.HasErrors.Should().BeFalse();
        host.ViewModel.Presets.IsDirty.Should().BeTrue();
    }

    [Fact]
    public void A_refresh_period_out_of_range_is_an_error_until_another_preset_is_loaded()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var filters = host.ViewModel.Filters;

        filters.InventoryRefreshMinutes = FiltersViewModel.InventoryRefreshMinutesLimit + 1;
        filters.HasErrors.Should().BeTrue();
        host.ViewModel.Presets.IsDirty.Should().BeFalse();

        host.ViewModel.Presets.DiscardCommand.Execute(null);

        filters.HasErrors.Should().BeFalse("the stored value is shown again");
        filters.InventoryRefreshMinutes.Should().Be(0);
    }

    private static Core.Inventory.FileInventorySnapshot SnapshotWith(string projectRoot, params string[] relativePaths)
    {
        var files = relativePaths
            .Select(path => new Core.Inventory.FileInventoryEntry(Path.Combine(projectRoot, path), path, Core.FileSystem.FileExtensions.FromFileName(path), 10, false, false, true, null))
            .ToList();
        return new Core.Inventory.FileInventorySnapshot
        {
            RootPath = projectRoot,
            Files = files,
            ExtensionCounts = files.GroupBy(file => file.Extension, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase)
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
