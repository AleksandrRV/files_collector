using FilesCollector.Core.Planning;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FilesCollector.Presentation.Services;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// Step 22: names checked in the dialogs, the prefix question, one Refresh (F5), the heaviest
/// files and "Remember scan root in preset" (decision 8).
/// </summary>
public sealed class RuleComfortTests : IDisposable
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("Default", "A preset with this name already exists.")]
    [InlineData("default ", "A preset with this name already exists.")]
    [InlineData("   ", "A preset name is required.")]
    [InlineData("a/b", "The preset name contains invalid file-name characters.")]
    public void The_preset_dialog_shows_why_a_name_cannot_be_used(string name, string error)
    {
        using var host = new ViewModelTestHost(_testDirectory);
        host.Dialogs.PromptAnswer = _ => name;

        host.ViewModel.Presets.NewCommand.Execute(null);

        host.Dialogs.PromptErrors.Should().Equal(error);
        host.PresetRepository.GetAll().Should().ContainSingle("nothing was created");
        host.ViewModel.StatusText.Should().NotBe(error, "the reason is shown in the dialog, not afterwards");
    }

    [Fact]
    public void Renaming_a_preset_to_its_own_name_is_allowed_by_the_dialog()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var presets = host.ViewModel.Presets;
        host.Dialogs.PromptAnswer = title => title == "New preset" ? "Work" : "work";
        presets.NewCommand.Execute(null);

        presets.RenameCommand.Execute(null);

        host.Dialogs.PromptErrors.Should().BeEmpty();
        presets.ActiveName.Should().Be("work");
    }

    [Fact]
    public void The_prefix_dialog_shows_why_a_name_cannot_be_used()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var prefixes = host.ViewModel.PrefixPresets;
        host.PrefixDialogs.PromptAnswer = _ => "Review";
        prefixes.NewCommand.Execute(null);

        host.PrefixDialogs.PromptAnswer = _ => " ";
        prefixes.SaveAsCommand.Execute(null);
        host.PrefixDialogs.PromptAnswer = _ => "review";
        prefixes.RenameCommand.Execute(null);

        host.PrefixDialogs.PromptErrors.Should().HaveCount(1, "renaming to the same name in another case is allowed").And.OnlyContain(error => error.Length > 0);
        prefixes.SelectedName.Should().Be("review");
        host.PrefixDialogs.Messages.Should().BeEmpty();
    }

    [Fact]
    public void The_question_about_unsaved_prefix_changes_names_the_prefix_preset()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var prefixes = host.ViewModel.PrefixPresets;
        host.PrefixDialogs.PromptAnswer = _ => "Review";
        prefixes.NewCommand.Execute(null);
        prefixes.Content = "Unsaved instructions";

        prefixes.ConfirmLeavingCurrent().Should().BeFalse();

        host.PrefixDialogs.Questions.Should().ContainSingle().Which.Should().Be(("Unsaved prefix changes", "Save changes to prefix preset 'Review'?"));
    }

    [Fact]
    public void Refresh_reads_the_history_again_and_needs_an_open_folder()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        // The walk after the cache was read must be over: F5 during a walk starts no second one.
        SpinWait.SpinUntil(() => host.Inventory.RefreshedRoots.Count == 1, WaitLimit).Should().BeTrue();
        host.RunPostedCallbacksUntil(() => !viewModel.Inventory.IsRefreshing);
        viewModel.RefreshCommand.CanExecute(null).Should().BeTrue();
        viewModel.History.Items.Should().BeEmpty();
        Directory.CreateDirectory(host.AppPaths.OutputsDirectory);
        File.WriteAllText(Path.Combine(host.AppPaths.OutputsDirectory, "2026.12.21_10-00-00_project.md"), "<!-- files-collector-report: 1 -->\n");

        viewModel.RefreshCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !viewModel.Inventory.IsRefreshing && viewModel.StatusText.StartsWith("Refreshed", StringComparison.Ordinal));

        viewModel.History.Items.Should().ContainSingle("a report written by another copy of the program shows after F5");

        using var empty = new ViewModelTestHost(Path.Combine(_testDirectory, "first-run"), openProjectRoot: false);
        empty.ViewModel.HasScanRoot.Should().BeFalse();
        empty.ViewModel.RefreshCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public void Refresh_during_a_walk_does_not_start_another_walk()
    {
        using var gate = new ManualResetEventSlim();
        HeldRefreshStore? store = null;
        using var host = new ViewModelTestHost(_testDirectory, root => store = new HeldRefreshStore(ViewModelTestHost.CreateProjectSnapshot(root), gate));
        SpinWait.SpinUntil(() => store!.RefreshedRoots.Count == 1, WaitLimit).Should().BeTrue("the startup walk is held");

        host.ViewModel.RefreshCommand.CanExecute(null).Should().BeTrue("F5 stays available during a walk");
        host.ViewModel.RefreshCommand.Execute(null);
        Thread.Sleep(200);

        store!.RefreshedRoots.Should().ContainSingle();
        host.ViewModel.StatusText.Should().StartWith("Tree reloaded", "the tree, the .gitignore files and the history were read again");
        gate.Set();
        host.RunPostedCallbacksUntil(() => !host.ViewModel.Inventory.IsRefreshing);
    }

    [Fact]
    public void The_heaviest_files_are_the_largest_files_whose_content_is_collected()
    {
        var items = new List<CollectionPlanItem>
        {
            Item("small.cs", CollectionMode.Full, 100),
            Item("big.cs", CollectionMode.Full, 3000),
            Item("api.cs", CollectionMode.Signatures, 900),
            Item("listed.bin", CollectionMode.Listed, 90_000),
            Item("excluded.log", CollectionMode.Excluded, 80_000),
            Item("empty.cs", CollectionMode.Full, 0),
            Item("A2.cs", CollectionMode.Full, 900)
        };
        items.AddRange(Enumerable.Range(0, 30).Select(index => Item($"many/{index:00}.cs", CollectionMode.Full, 10)));
        var plan = new CollectionPlan(items, new Dictionary<string, int>());

        var heaviest = PlanSummaryViewModel.GetHeaviestFiles(plan);

        heaviest.Should().HaveCount(PlanSummaryViewModel.HeavyFileLimit);
        heaviest.Take(4).Select(item => item.RelativePath).Should().Equal(["big.cs", "A2.cs", "api.cs", "small.cs"], "equal sizes by path, case ignored");
        heaviest.Should().NotContain(item => item.RelativePath == "listed.bin" || item.RelativePath == "excluded.log" || item.RelativePath == "empty.cs");
        var big = heaviest[0];
        big.TotalBytes.Should().Be(plan.EstimatedBytes);
        big.Tokens.Should().Be(750);
        big.TokensText.Should().Be("~750 tokens");
        big.ShareText.Should().Be($"{3000d / plan.EstimatedBytes * 100:F0}%");
        heaviest[2].ModeText.Should().Be("Signatures");
        heaviest[2].FileName.Should().Be("api.cs");
        heaviest[1].ModeText.Should().Be("Full");
        PlanSummaryViewModel.GetHeaviestFiles(plan, 2).Should().HaveCount(2);
    }

    [Theory]
    [InlineData(1000, 1000, "100%")]
    [InlineData(250, 1000, "25%")]
    [InlineData(5, 1000, "0.5%")]
    [InlineData(1, 10_000, "<0.1%")]
    [InlineData(1, 0, "<0.1%")]
    public void The_share_of_a_heavy_file_is_rounded_for_reading(long size, long total, string expected)
    {
        // Like sizes and tokens, the share is shown in the culture of Windows: "0,5%" on a Russian system.
        var inCurrentCulture = expected.Replace(".", System.Globalization.CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator, StringComparison.Ordinal);

        new HeavyFileItem("a.cs", CollectionMode.Full, size, total).ShareText.Should().Be(inCurrentCulture);
    }

    [Fact]
    public void The_window_shows_the_heaviest_files_of_the_plan()
    {
        using var host = RuleUndoRedoTests.CreateHost(_testDirectory);
        var plan = host.ViewModel.Plan;

        plan.HasHeaviestFiles.Should().BeTrue();
        plan.HeaviestFiles.Select(item => item.RelativePath).Take(2).Should().Equal("docs/guide.md", "docs/notes.txt");
        plan.HeaviestFiles.Should().HaveCount(15);

        host.ViewModel.Formats.DefaultMode = CollectionMode.Listed;
        host.WaitForPlan();

        plan.HasHeaviestFiles.Should().BeFalse("listed files add no content");
    }

    [Fact]
    public void New_and_existing_presets_remember_their_folder()
    {
        using var host = new ViewModelTestHost(_testDirectory);

        host.ViewModel.Presets.RememberScanRoot.Should().BeTrue();
        host.PresetRepository.GetAll().Should().OnlyContain(preset => preset.RememberScanRoot);
    }

    [Fact]
    public void A_preset_that_does_not_remember_its_folder_keeps_the_open_folder()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var other = CreateFolder("other");
        host.PresetRepository.Save(new Preset { Id = Guid.NewGuid(), Name = "Remembers", ScanRootPath = other });
        var anyFolder = new Preset { Id = Guid.NewGuid(), Name = "Any folder", ScanRootPath = other, RememberScanRoot = false };
        host.PresetRepository.Save(anyFolder);

        host.ViewModel.Presets.SelectedId = anyFolder.Id;

        host.ViewModel.Presets.ActiveName.Should().Be("Any folder");
        host.ViewModel.ScanRoot.Should().Be(host.ProjectRoot, "the preset does not change the folder");
        host.ViewModel.Presets.RememberScanRoot.Should().BeFalse();
        host.ViewModel.Presets.IsDirty.Should().BeFalse();

        host.ViewModel.Presets.SelectedId = host.PresetRepository.GetAll().Single(preset => preset.Name == "Remembers").Id;

        host.ViewModel.ScanRoot.Should().Be(other, "a preset that remembers its folder opens it, as before");
    }

    [Fact]
    public void Turning_the_option_off_is_a_change_and_the_saved_preset_stores_no_folder()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var presets = host.ViewModel.Presets;

        presets.RememberScanRoot = false;

        presets.IsDirty.Should().BeTrue();
        host.ViewModel.StatusText.Should().Be("Preset 'Default' keeps the open folder once saved.");
        presets.SaveCommand.Execute(null);
        var saved = host.PresetRepository.Get(PresetDefaults.DefaultPresetId)!;
        saved.RememberScanRoot.Should().BeFalse();
        saved.ScanRootPath.Should().BeEmpty();

        host.ViewModel.OpenRoot(CreateFolder("other")).Should().BeTrue();
        presets.IsDirty.Should().BeFalse("the preset is not tied to a folder");

        presets.RememberScanRoot = true;
        presets.IsDirty.Should().BeTrue();
        presets.SaveCommand.Execute(null);
        host.PresetRepository.Get(PresetDefaults.DefaultPresetId)!.ScanRootPath.Should().Be(host.ViewModel.ScanRoot);
    }

    [Fact]
    public void The_option_is_a_change_also_without_an_open_folder()
    {
        using var host = new ViewModelTestHost(_testDirectory, openProjectRoot: false);
        host.ViewModel.HasScanRoot.Should().BeFalse();

        host.ViewModel.Presets.RememberScanRoot = false;

        host.ViewModel.Presets.IsDirty.Should().BeTrue();
    }

    [Fact]
    public void Discarding_brings_the_saved_option_back()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var presets = host.ViewModel.Presets;
        var changes = new List<string?>();
        presets.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        presets.RememberScanRoot = false;

        presets.DiscardCommand.Execute(null);

        presets.RememberScanRoot.Should().BeTrue();
        presets.IsDirty.Should().BeFalse();
        changes.Count(name => name == nameof(PresetsViewModel.RememberScanRoot)).Should().Be(2, "the checkbox follows both changes");
    }

    [Fact]
    public void At_startup_a_preset_without_a_folder_opens_the_folder_used_last()
    {
        var other = CreateFolder("other");
        using (var first = new ViewModelTestHost(_testDirectory))
        {
            first.ViewModel.OpenRoot(other).Should().BeTrue();
            first.ViewModel.Presets.RememberScanRoot = false;
            first.ViewModel.Presets.SaveCommand.Execute(null);
        }

        using var restarted = new ViewModelTestHost(_testDirectory, openProjectRoot: false);

        restarted.ViewModel.ScanRoot.Should().Be(other);
        restarted.ViewModel.Presets.RememberScanRoot.Should().BeFalse();
    }

    [Fact]
    public void An_exported_preset_keeps_the_option()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var presets = host.ViewModel.Presets;
        presets.RememberScanRoot = false;
        var exportPath = Path.Combine(_testDirectory, "any.preset.json");
        host.FilePicker.FileToSave = exportPath;
        presets.ExportCommand.Execute(null);

        host.FilePicker.FileToOpen = exportPath;
        host.Dialogs.SaveChangesAnswer = _ => UnsavedChangesDecision.Discard;
        presets.ImportCommand.Execute(null);

        presets.ActiveName.Should().NotBe("Default");
        presets.RememberScanRoot.Should().BeFalse();
        host.ViewModel.ScanRoot.Should().Be(host.ProjectRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private static CollectionPlanItem Item(string path, CollectionMode mode, long size)
    {
        return new CollectionPlanItem(path, path, mode, size, null);
    }

    private string CreateFolder(string name)
    {
        var path = Path.GetFullPath(Path.Combine(_testDirectory, name));
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>The walk waits for the gate (on its worker thread).</summary>
    private sealed class HeldRefreshStore(Core.Inventory.FileInventorySnapshot snapshot, ManualResetEventSlim gate) : ViewModelTestHost.StubInventoryStore(snapshot)
    {
        public override Core.Inventory.FileInventorySnapshot Refresh(string rootPath, IReadOnlyCollection<string>? excludedDirectories, bool followReparsePoints, IProgress<Core.Inventory.InventoryRefreshProgress>? progress, CancellationToken cancellationToken)
        {
            var result = base.Refresh(rootPath, excludedDirectories, followReparsePoints, progress, cancellationToken);
            gate.Wait(WaitLimit, cancellationToken);
            return result;
        }
    }
}
