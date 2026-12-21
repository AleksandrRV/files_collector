using FilesCollector.Core.Rules;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>Step 22: the undo history of the path rules on its own.</summary>
public sealed class RuleHistoryTests
{
    private static readonly PathRule A = new("a.txt", PathRuleKind.File, CollectionMode.Excluded);
    private static readonly PathRule B = new("b", PathRuleKind.Directory, CollectionMode.Listed);
    private static readonly PathRule C = new("c.txt", PathRuleKind.File, CollectionMode.Signatures);

    [Fact]
    public void Undo_and_redo_walk_the_changes_back_and_forth()
    {
        var history = new RuleHistory();
        history.Reset([]);
        history.Record([], [A], "first").Should().BeTrue();
        history.Record([A], [A, B], "second").Should().BeTrue();
        history.UndoCount.Should().Be(2);
        history.UndoDescription.Should().Be("second");
        history.EndsWith([A, B]).Should().BeTrue();

        history.Undo()!.Before.Should().Equal(A);
        history.EndsWith([A]).Should().BeTrue();
        history.RedoDescription.Should().Be("second");
        history.Undo()!.Before.Should().BeEmpty();
        history.CanUndo.Should().BeFalse();
        history.Undo().Should().BeNull();
        history.UndoDescription.Should().BeNull();

        history.Redo()!.After.Should().Equal(A);
        history.Redo()!.After.Should().Equal(A, B);
        history.CanRedo.Should().BeFalse();
        history.Redo().Should().BeNull();
        history.RedoDescription.Should().BeNull();
    }

    [Fact]
    public void A_new_change_drops_what_could_be_redone()
    {
        var history = new RuleHistory();
        history.Record([], [A], "first");
        history.Undo();

        history.Record([], [C], "other");

        history.CanRedo.Should().BeFalse();
        history.EndsWith([C]).Should().BeTrue();
    }

    [Fact]
    public void A_change_without_a_difference_is_not_kept()
    {
        var history = new RuleHistory();

        history.Record([A, B], [A, B], "nothing").Should().BeFalse();

        history.CanUndo.Should().BeFalse();
    }

    [Fact]
    public void The_order_of_the_rules_is_a_difference()
    {
        // The order decides which of two rules for the same item wins; undo restores it exactly.
        var history = new RuleHistory();

        history.Record([A, B], [B, A], "reordered").Should().BeTrue();
        history.EndsWith([A, B]).Should().BeFalse();
    }

    [Fact]
    public void At_most_a_hundred_changes_are_kept()
    {
        var history = new RuleHistory();
        for (var index = 0; index < RuleHistory.MaxSteps + 5; index++)
        {
            history.Record([new PathRule($"{index}.txt", PathRuleKind.File, CollectionMode.Excluded)], [new PathRule($"{index + 1}.txt", PathRuleKind.File, CollectionMode.Excluded)], $"change {index}");
        }

        history.UndoCount.Should().Be(RuleHistory.MaxSteps);
        RuleChange? last = null;
        while (history.Undo() is { } change)
        {
            last = change;
        }

        last!.Description.Should().Be("change 5", "the oldest five were dropped");
    }

    [Fact]
    public void Reset_starts_over_with_the_given_rules()
    {
        var history = new RuleHistory();
        history.Record([], [A], "first");
        history.Undo();

        history.Reset([B]);

        history.CanUndo.Should().BeFalse();
        history.CanRedo.Should().BeFalse();
        history.EndsWith([B]).Should().BeTrue();
    }

    [Fact]
    public void The_history_keeps_its_own_copies_of_the_rules()
    {
        var history = new RuleHistory();
        var before = new List<PathRule>();
        var after = new List<PathRule> { A };
        history.Record(before, after, "first");
        after.Add(B);
        before.Add(C);

        history.EndsWith([A]).Should().BeTrue();
        history.Undo()!.Before.Should().BeEmpty();
    }
}
