using FilesCollector.Core.Inventory;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FilesCollector.Presentation.Services;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// Step 22: every rule change can be undone (Ctrl+Z) and redone (Ctrl+Y), a folder rule that
/// replaced rules inside the folder brings them all back, and a large replacement is asked about.
/// </summary>
public sealed class RuleUndoRedoTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void A_file_rule_can_be_undone_and_redone()
    {
        using var host = CreateHost();
        var tree = host.ViewModel.Tree;
        tree.UndoRuleChangeCommand.CanExecute(null).Should().BeFalse();
        tree.UndoDescription.Should().Be("Nothing to undo");
        var undoChanges = 0;
        var redoChanges = 0;
        var descriptionChanges = 0;
        tree.UndoRuleChangeCommand.CanExecuteChanged += (_, _) => undoChanges++;
        tree.RedoRuleChangeCommand.CanExecuteChanged += (_, _) => redoChanges++;
        tree.PropertyChanged += (_, e) => descriptionChanges += e.PropertyName is nameof(TreeViewModel.UndoDescription) or nameof(TreeViewModel.RedoDescription) ? 1 : 0;

        Select(host, "src/Program.cs");
        tree.ApplyMode(CollectionMode.Excluded);
        undoChanges.Should().BePositive("the button and Ctrl+Z become available");
        redoChanges.Should().BePositive();
        descriptionChanges.Should().BePositive("the tooltips follow");
        host.WaitForPlan();
        host.Session.Rules.Rules.Should().Equal(new PathRule("src/Program.cs", PathRuleKind.File, CollectionMode.Excluded));
        tree.UndoDescription.Should().Be("Undo: Program.cs → Excluded (Ctrl+Z)");
        var excludedBefore = host.ViewModel.Plan.ExcludedCount;

        tree.UndoRuleChangeCommand.Execute(null);
        host.WaitForPlan();

        host.Session.Rules.Rules.Should().BeEmpty();
        host.ViewModel.StatusText.Should().Be("Undone: Program.cs → Excluded");
        host.ViewModel.Plan.ExcludedCount.Should().Be(excludedBefore - 1, "the plan follows the undone rule");
        tree.UndoRuleChangeCommand.CanExecute(null).Should().BeFalse();
        tree.RedoRuleChangeCommand.CanExecute(null).Should().BeTrue();
        tree.RedoDescription.Should().Be("Redo: Program.cs → Excluded (Ctrl+Y)");
        FindNode(host, "src/Program.cs").EffectiveMode.Should().Be(CollectionMode.Full, "the tree shows the undone rule at once");

        tree.RedoRuleChangeCommand.Execute(null);
        host.WaitForPlan();

        host.Session.Rules.Rules.Should().ContainSingle().Which.Mode.Should().Be(CollectionMode.Excluded);
        host.ViewModel.StatusText.Should().Be("Redone: Program.cs → Excluded");
        host.ViewModel.Plan.ExcludedCount.Should().Be(excludedBefore);
        tree.RedoRuleChangeCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public void Undoing_a_folder_rule_brings_back_the_rules_it_replaced()
    {
        using var host = CreateHost();
        var tree = host.ViewModel.Tree;
        tree.ApplyMode(Files("src/lib/f00.cs", "src/lib/f01.cs"), CollectionMode.Excluded);
        tree.ApplyMode(Files("src/lib/f02.cs"), CollectionMode.Signatures);
        var before = host.Session.Rules.Rules.ToList();
        before.Should().HaveCount(3);

        Select(host, "src");
        tree.ApplyMode(CollectionMode.Listed);

        host.Session.Rules.Rules.Should().Equal(new PathRule("src", PathRuleKind.Directory, CollectionMode.Listed));
        host.ViewModel.StatusText.Should().Contain("3 rule(s) inside replaced; Ctrl+Z undoes");
        host.Dialogs.Questions.Should().BeEmpty("fewer than 10 rules are replaced without a question");

        tree.UndoRuleChangeCommand.Execute(null);

        host.Session.Rules.Rules.Should().Equal(before, "all three rules come back, in their order");
        tree.UndoRuleChangeCommand.Execute(null);
        host.Session.Rules.Rules.Select(rule => rule.RelativePath).Should().Equal(["src/lib/f00.cs", "src/lib/f01.cs"], "f02 was the second change");
    }

    [Fact]
    public void A_folder_rule_that_replaces_many_rules_is_asked_about_first()
    {
        using var host = CreateHost();
        var tree = host.ViewModel.Tree;
        var targets = Enumerable.Range(0, 12).Select(index => new RuleTarget($"src/lib/f{index:00}.cs", IsDirectory: false)).ToList();
        tree.ApplyMode(targets, CollectionMode.Excluded).Should().Be(12);
        var before = host.Session.Rules.Rules.ToList();

        Select(host, "src");
        tree.ApplyMode(CollectionMode.Full);

        var question = host.Dialogs.Questions.Should().ContainSingle().Subject;
        question.Title.Should().Be("Replace rules inside the folder");
        question.Message.Should().Contain("12 rules inside \"src\"").And.Contain("Ctrl+Z brings them back");
        host.Session.Rules.Rules.Should().Equal(before, "the answer was No");
        host.ViewModel.StatusText.Should().Be("The folder rule was not applied.");
        tree.UndoDescription.Should().Be("Undo: 12 items → Excluded (Ctrl+Z)", "a declined change is not kept");

        host.Dialogs.ConfirmAnswer = (_, _) => true;
        tree.ApplyMode(CollectionMode.Full);

        host.Session.Rules.Rules.Should().ContainSingle().Which.Kind.Should().Be(PathRuleKind.Directory);
        tree.UndoRuleChangeCommand.Execute(null);
        host.Session.Rules.Rules.Should().Equal(before);
    }

    [Fact]
    public void Folder_rules_set_for_several_items_are_asked_about_as_well()
    {
        using var host = CreateHost();
        var tree = host.ViewModel.Tree;
        tree.ApplyMode(Enumerable.Range(0, 10).Select(index => new RuleTarget($"src/lib/f{index:00}.cs", false)).ToList(), CollectionMode.Listed);

        tree.ApplyMode([new RuleTarget("src/lib", true), new RuleTarget("docs/guide.md", false)], CollectionMode.Excluded).Should().Be(0);

        host.Dialogs.Questions.Should().ContainSingle().Which.Message.Should().Contain("10 rules inside \"src/lib\"");
        host.Session.Rules.Rules.Should().HaveCount(10);
    }

    [Fact]
    public void Rules_set_again_on_the_selected_items_are_not_counted_as_replaced()
    {
        using var host = CreateHost();
        var tree = host.ViewModel.Tree;
        var files = Enumerable.Range(0, 12).Select(index => new RuleTarget($"src/lib/f{index:00}.cs", false)).ToList();
        tree.ApplyMode(files, CollectionMode.Listed);

        // The folder and the same twelve files: the files get their rules again.
        tree.ApplyMode([new RuleTarget("src/lib", true), .. files], CollectionMode.Excluded).Should().Be(13);

        host.Dialogs.Questions.Should().BeEmpty();
        host.Session.Rules.Rules.Should().HaveCount(13).And.OnlyContain(rule => rule.Mode == CollectionMode.Excluded);
    }

    [Fact]
    public void Several_items_from_the_search_list_are_undone_in_one_step()
    {
        using var host = CreateHost();
        var search = host.ViewModel.Search;
        search.Delay = TimeSpan.Zero;
        search.Text = "lib/f0";
        search.SetSelection(search.Results.ToList());
        search.Results.Should().HaveCount(10);

        search.ApplyModeCommand.Execute(CollectionMode.Signatures);
        host.Session.Rules.Rules.Should().HaveCount(10);

        host.ViewModel.Tree.UndoRuleChangeCommand.Execute(null);

        host.Session.Rules.Rules.Should().BeEmpty();
        host.ViewModel.StatusText.Should().Be("Undone: 10 items → Signatures");
        search.Results.Should().OnlyContain(row => row.RuleMode == CollectionMode.Full, "the list shows the undone rules");
    }

    [Fact]
    public void A_declined_folder_rule_from_the_search_list_says_so()
    {
        using var host = CreateHost();
        host.ViewModel.Tree.ApplyMode(Enumerable.Range(0, 12).Select(index => new RuleTarget($"src/lib/f{index:00}.cs", false)).ToList(), CollectionMode.Listed);
        var search = host.ViewModel.Search;
        search.Delay = TimeSpan.Zero;
        host.ViewModel.Settings.SearchIncludeFolders = true;
        search.Text = "src/lib";
        search.SetSelection([search.Results.Single(row => row.IsDirectory && row.RelativePath == "src/lib")]);

        search.ApplyModeCommand.Execute(CollectionMode.Excluded);

        host.Dialogs.Questions.Should().ContainSingle();
        host.ViewModel.StatusText.Should().Be("The folder rule was not applied.");
        host.Session.Rules.Rules.Should().HaveCount(12);
    }

    [Fact]
    public void Resetting_a_rule_can_be_undone()
    {
        using var host = CreateHost();
        var tree = host.ViewModel.Tree;
        Select(host, "docs/guide.md");
        tree.ApplyMode(CollectionMode.Listed);
        tree.ResetLocalRuleCommand.Execute(null);
        host.Session.Rules.Rules.Should().BeEmpty();

        tree.UndoDescription.Should().Be("Undo: Reset rule of guide.md (Ctrl+Z)");
        tree.UndoRuleChangeCommand.Execute(null);

        host.Session.Rules.Rules.Should().ContainSingle().Which.Mode.Should().Be(CollectionMode.Listed);
        tree.ResetLocalRuleCommand.CanExecute(null).Should().BeTrue("the commands follow the undone change");
    }

    [Fact]
    public void A_new_change_cannot_be_followed_by_a_redo()
    {
        using var host = CreateHost();
        var tree = host.ViewModel.Tree;
        tree.ApplyMode(Files("src/lib/f00.cs"), CollectionMode.Excluded);
        tree.UndoRuleChangeCommand.Execute(null);
        tree.RedoRuleChangeCommand.CanExecute(null).Should().BeTrue();

        tree.ApplyMode(Files("src/lib/f01.cs"), CollectionMode.Excluded);

        tree.RedoRuleChangeCommand.CanExecute(null).Should().BeFalse();
        tree.RedoDescription.Should().Be("Nothing to redo");
    }

    [Fact]
    public void A_change_that_changes_nothing_is_not_kept()
    {
        using var host = CreateHost();
        var tree = host.ViewModel.Tree;
        tree.ApplyMode(Files("src/lib/f00.cs"), CollectionMode.Excluded);
        tree.ApplyMode(Files("src/lib/f00.cs"), CollectionMode.Excluded);

        tree.UndoRuleChangeCommand.Execute(null);

        tree.UndoRuleChangeCommand.CanExecute(null).Should().BeFalse("the same rule set twice is one change");
    }

    [Fact]
    public void Saving_keeps_the_history_and_undo_marks_the_preset_as_changed()
    {
        using var host = CreateHost();
        var tree = host.ViewModel.Tree;
        var presets = host.ViewModel.Presets;
        tree.ApplyMode(Files("src/lib/f00.cs"), CollectionMode.Excluded);
        presets.IsDirty.Should().BeTrue();

        presets.SaveCommand.Execute(null);
        presets.IsDirty.Should().BeFalse();
        tree.UndoRuleChangeCommand.CanExecute(null).Should().BeTrue("saving does not change the rules");

        tree.UndoRuleChangeCommand.Execute(null);
        presets.IsDirty.Should().BeTrue("the rules differ from the saved ones again");

        tree.RedoRuleChangeCommand.Execute(null);
        presets.IsDirty.Should().BeFalse("the rules are the saved ones again");
    }

    [Fact]
    public void Another_preset_or_discarding_starts_the_history_over()
    {
        using var host = CreateHost();
        var tree = host.ViewModel.Tree;
        var presets = host.ViewModel.Presets;
        tree.ApplyMode(Files("src/lib/f00.cs"), CollectionMode.Excluded);

        host.Dialogs.SaveChangesAnswer = _ => UnsavedChangesDecision.Discard;
        presets.DiscardCommand.Execute(null);
        tree.UndoRuleChangeCommand.CanExecute(null).Should().BeFalse("the rules of the saved preset replaced the changed ones");

        // An undone change, then another preset with the same (no) rules: nothing of the first preset is redone there.
        tree.ApplyMode(Files("src/lib/f01.cs"), CollectionMode.Excluded);
        tree.UndoRuleChangeCommand.Execute(null);
        var other = new Preset { Id = Guid.NewGuid(), Name = "Other", ScanRootPath = host.ProjectRoot };
        host.PresetRepository.Save(other);
        presets.SelectedId = other.Id;

        presets.ActiveName.Should().Be("Other");
        tree.UndoRuleChangeCommand.CanExecute(null).Should().BeFalse();
        tree.RedoRuleChangeCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public void Excluding_a_heavy_file_can_be_undone()
    {
        using var host = CreateHost();
        var plan = host.ViewModel.Plan;
        plan.HeaviestFiles[0].RelativePath.Should().Be("docs/guide.md");

        plan.ExcludeHeavyFileCommand.Execute(plan.HeaviestFiles[0]);
        host.WaitForPlan();

        host.Session.Rules.Rules.Should().Equal(new PathRule("docs/guide.md", PathRuleKind.File, CollectionMode.Excluded));
        host.ViewModel.StatusText.Should().Be("Excluded: docs/guide.md (Ctrl+Z undoes)");
        plan.HeaviestFiles.Should().NotContain(item => item.RelativePath == "docs/guide.md");

        host.ViewModel.Tree.UndoRuleChangeCommand.Execute(null);
        host.WaitForPlan();

        plan.HeaviestFiles[0].RelativePath.Should().Be("docs/guide.md");
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    internal static IReadOnlyCollection<RuleTarget> Files(params string[] relativePaths)
    {
        return relativePaths.Select(path => new RuleTarget(path, IsDirectory: false)).ToList();
    }

    /// <summary>Selects the tree item of <paramref name="relativePath"/>, expanding the folders above it.</summary>
    internal static void Select(ViewModelTestHost host, string relativePath)
    {
        host.ViewModel.Tree.SelectedNode = FindNode(host, relativePath);
    }

    internal static FileTreeNode FindNode(ViewModelTestHost host, string relativePath)
    {
        var node = host.ViewModel.Tree.RootNodes.Single();
        foreach (var name in relativePath.Split('/'))
        {
            node.IsExpanded = true;
            node = node.Children.Single(child => child.DisplayName == name);
        }

        return node;
    }

    /// <summary>
    /// The project of these tests: <c>src/Program.cs</c>, twelve files in <c>src/lib</c>, and
    /// two larger files in <c>docs</c> (<c>guide.md</c> is the largest).
    /// </summary>
    internal static ViewModelTestHost CreateHost(string testDirectory)
    {
        return new ViewModelTestHost(testDirectory, root =>
        {
            var files = new List<(string Path, string Content)> { ("src/Program.cs", "class Program { }\n"), ("docs/guide.md", new string('g', 4000)), ("docs/notes.txt", new string('n', 2000)) };
            files.AddRange(Enumerable.Range(0, 12).Select(index => ($"src/lib/f{index:00}.cs", new string('x', 100 + index))));
            var entries = files.Select(file =>
            {
                var fullPath = Path.Combine(root, file.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, file.Content);
                return new FileInventoryEntry(fullPath, file.Path, Path.GetExtension(file.Path), file.Content.Length, false, false, true, null);
            }).ToList();
            return new ViewModelTestHost.StubInventoryStore(new FileInventorySnapshot
            {
                RootPath = root,
                Files = entries,
                ExtensionCounts = entries.GroupBy(entry => entry.Extension, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase)
            });
        });
    }

    private ViewModelTestHost CreateHost()
    {
        return CreateHost(_testDirectory);
    }
}
