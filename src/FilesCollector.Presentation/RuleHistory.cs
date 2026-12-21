using FilesCollector.Core.Rules;

namespace FilesCollector.Presentation;

/// <summary>
/// Undo and redo of path rule changes (Ctrl+Z, Ctrl+Y): every change keeps the rules before
/// and after it, so a folder rule that replaced the rules inside the folder brings them all
/// back on undo.
/// </summary>
/// <remarks>
/// The history belongs to the rules of one preset: when the rules are replaced by others
/// (another preset, "Discard", an import), it starts over. Saving keeps it, because the
/// rules stay the same. At most <see cref="MaxSteps"/> changes are kept. Called on the UI thread.
/// </remarks>
public sealed class RuleHistory
{
    /// <summary>The most changes that can be undone.</summary>
    public const int MaxSteps = 100;

    private readonly List<RuleChange> _undo = [];
    private readonly List<RuleChange> _redo = [];
    private IReadOnlyList<PathRule> _current = [];

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    /// <summary>What <see cref="Undo"/> would undo; <see langword="null"/> when nothing.</summary>
    public string? UndoDescription => _undo.Count > 0 ? _undo[^1].Description : null;

    /// <summary>What <see cref="Redo"/> would redo; <see langword="null"/> when nothing.</summary>
    public string? RedoDescription => _redo.Count > 0 ? _redo[^1].Description : null;

    /// <summary>The number of changes that can be undone.</summary>
    public int UndoCount => _undo.Count;

    /// <summary>Starts over with <paramref name="rules"/> as they are now.</summary>
    public void Reset(IReadOnlyList<PathRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        _undo.Clear();
        _redo.Clear();
        _current = rules.ToArray();
    }

    /// <summary>Whether <paramref name="rules"/> are the rules the history ends with (they were not replaced).</summary>
    public bool EndsWith(IReadOnlyList<PathRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        return _current.SequenceEqual(rules);
    }

    /// <summary>
    /// Keeps a change. A change that changed nothing is not kept; a new change makes the
    /// changes undone before it impossible to redo.
    /// </summary>
    /// <returns>Whether the change was kept.</returns>
    public bool Record(IReadOnlyList<PathRule> before, IReadOnlyList<PathRule> after, string description)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        PathRule[] beforeRules = [.. before];
        PathRule[] afterRules = [.. after];
        if (beforeRules.AsSpan().SequenceEqual(afterRules))
        {
            return false;
        }

        _undo.Add(new RuleChange(beforeRules, afterRules, description));
        if (_undo.Count > MaxSteps)
        {
            _undo.RemoveAt(0);
        }

        _redo.Clear();
        _current = afterRules;
        return true;
    }

    /// <summary>The change to undo, moved to the redo list; <see langword="null"/> when there is none.</summary>
    public RuleChange? Undo()
    {
        if (_undo.Count == 0)
        {
            return null;
        }

        var change = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(change);
        _current = change.Before;
        return change;
    }

    /// <summary>The change to redo, moved back to the undo list; <see langword="null"/> when there is none.</summary>
    public RuleChange? Redo()
    {
        if (_redo.Count == 0)
        {
            return null;
        }

        var change = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(change);
        _current = change.After;
        return change;
    }
}

/// <summary>One change of the path rules: all rules before and after it.</summary>
public sealed record RuleChange(IReadOnlyList<PathRule> Before, IReadOnlyList<PathRule> After, string Description);
