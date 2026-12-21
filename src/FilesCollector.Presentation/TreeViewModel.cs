using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Rules;
using FilesCollector.Presentation.Localization;
using FilesCollector.Presentation.Services;
using FilesCollector.Presentation.Session;

namespace FilesCollector.Presentation;

/// <summary>
/// The "File tree" tab and the rule panel under it: the folder tree of the scan root, read
/// from the inventory, its view filters, and the path rules set on its items (also for the
/// search list, see <see cref="SearchViewModel"/>).
/// </summary>
/// <remarks>
/// <para>
/// The tree, the search and the plan share one source: the inventory snapshot and its folder
/// index (<see cref="InventoryTree"/>). Expanding a folder reads its children from memory, so a
/// folder of ten thousand files opens at once; the disk is never read here. The tree shows
/// what the plan collects from: the files of the inventory except those hidden by .gitignore,
/// and every folder, empty ones and those that are not walked included.
/// </para>
/// <para>
/// A new inventory (a file saved, F5, another preset, other .gitignore rules) updates the tree
/// in place: the nodes that are still there stay, with their expanded state and the
/// selection, and only the folders whose content changed are touched.
/// </para>
/// <para>
/// Every change of the path rules — from the tree, the search list, the heaviest files or the
/// secret check — goes through here and can be undone (<see cref="UndoRuleChangeCommand"/>,
/// Ctrl+Z) and redone (Ctrl+Y). A folder rule that would replace many rules inside the folder
/// is confirmed first.
/// </para>
/// <para>
/// Every node shows the rule that applies to it and, for a file in the plan, the plan's mode
/// and reason, so the tree agrees with the statistics and the report. The search does not
/// filter the tree: while it is active a flat list replaces the tree, which keeps its
/// expanded folders for when the search is cleared. Members are called on the UI thread.
/// </para>
/// </remarks>
public sealed partial class TreeViewModel : ObservableObject
{
    /// <summary>The text under the root while the inventory of the scan root is not ready.</summary>
    public static string ReadingInventoryText => UiText.ReadingFolder;

    private static string NoSelectionDetails => UiText.SelectFileFolderViewDetails;

    /// <summary>More changes in one folder than this replace its children in one update.</summary>
    private const int MaxSingleChanges = 32;

    /// <summary>A folder rule that would replace at least this many rules inside the folder is confirmed first.</summary>
    public const int LargeCascadeThreshold = 10;

    private readonly InventoryService _inventory;
    private readonly SessionState _session;
    private readonly PlanService _plan;
    private readonly UiServices _ui;
    private readonly RuleHistory _history = new();
    private Guid? _historyPresetId;

    public TreeViewModel(InventoryService inventory, SessionState session, PlanService plan, UiServices ui)
    {
        _inventory = inventory;
        _session = session;
        _plan = plan;
        _ui = ui;
        _plan.PlanChanged += (_, _) => RefreshRulePresentation();
        _inventory.SnapshotChanged += (_, _) => Synchronize();
    }

    /// <summary>Raised after a path rule was set or removed; the plan must be recalculated.</summary>
    public event EventHandler? RulesChanged;

    public ObservableCollection<FileTreeNode> RootNodes { get; } = [];

    public int RuleCount => _session.Rules.Rules.Count;

    [ObservableProperty]
    private bool showFiles = true;

    [ObservableProperty]
    private bool showFolders = true;

    [ObservableProperty]
    private bool showLocalRulesOnly;

    [ObservableProperty]
    private bool showExcludedOnly;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplySelectedModeCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResetLocalRuleCommand))]
    private FileTreeNode? selectedNode;

    [ObservableProperty]
    private string selectedNodeDetails = NoSelectionDetails;

    /// <summary>The mode chosen in the rule panel; it follows the rule of the selected item.</summary>
    [ObservableProperty]
    private CollectionMode selectedMode = CollectionMode.Full;

    /// <summary>The item the context menu acts on (see <see cref="PrepareContextMenu"/>).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyContextModeCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResetContextRuleCommand))]
    private FileTreeNode? contextMenuTarget;

    /// <summary>
    /// Shows the scan root (from the session) as a new tree, expanded. Its children appear
    /// as soon as the inventory of the root is ready.
    /// </summary>
    public void Load()
    {
        SelectedNode = null;
        ContextMenuTarget = null;
        RootNodes.Clear();
        var rootNode = FileTreeNode.CreateRoot(_session.ScanRoot);
        Attach(rootNode);
        ApplyRuleResolution(rootNode);
        RootNodes.Add(rootNode);
        rootNode.IsExpanded = true;
        ApplyFilter();
    }

    /// <summary>Removes every node, for example while the scan root changes.</summary>
    public void Clear()
    {
        RootNodes.Clear();
        SelectedNode = null;
        ContextMenuTarget = null;
    }

    /// <summary>
    /// Brings the tree in line with the current inventory and .gitignore rules, keeping the
    /// expanded folders and the selection. Does nothing while no tree is shown or the inventory
    /// of the root is not ready (it calls this itself when it is).
    /// </summary>
    public void Synchronize()
    {
        if (RootNodes is not [var root] || !_session.IsCurrentRoot(root.FullPath) || !_inventory.TryGetCurrentTree(out var tree))
        {
            return;
        }

        Synchronize(root, tree.Root, tree, _session.GitIgnoreFilter);
        RestoreSelection();
        ApplyFilter();
    }

    /// <summary>Shows the children of a folder (from the inventory) the first time it is expanded.</summary>
    public void LoadChildren(FileTreeNode? node)
    {
        if (node is null || !node.IsDirectory || node.IsPlaceholder || node.AreChildrenLoaded || !node.IsTraversed)
        {
            return;
        }

        if (!_inventory.TryGetCurrentTree(out var tree) || RootNodes is not [var root] || !_session.IsCurrentRoot(root.FullPath))
        {
            if (node.RelativePath.Length == 0)
            {
                node.SetChildrenNotLoaded(hasChildren: true, isReadingInventory: true);
                ApplyFilter();
            }

            return;
        }

        if (!tree.TryGetFolder(node.RelativePath, out var folder))
        {
            node.SetChildrenNotLoaded(hasChildren: false);
            return;
        }

        Fill(node, folder, tree, _session.GitIgnoreFilter);
        ApplyFilter();
        _session.StatusText = UiText.LoadedItemsFrom(node.Children.Count, node.FullPath);
    }

    /// <summary>
    /// Called before the context menu opens on <paramref name="target"/>: the item under the
    /// mouse, or the selected item when the menu key was pressed. Returns false (the menu must
    /// not open) when there is no item: a right click on empty space never changes the rule of
    /// the item selected before.
    /// </summary>
    public bool PrepareContextMenu(FileTreeNode? target)
    {
        ContextMenuTarget = target is { IsPlaceholder: false } ? target : null;
        return ContextMenuTarget is not null;
    }

    /// <summary>Sets a rule on the selected item; a folder rule replaces the rules inside the folder.</summary>
    public void ApplyMode(CollectionMode mode)
    {
        if (SelectedNode is { IsPlaceholder: false } node)
        {
            ApplyMode(node, mode);
        }
    }

    /// <summary>The change Ctrl+Z would undo, for the tooltip of the button; empty when none.</summary>
    public string UndoDescription => _history.UndoDescription is { } description ? UiText.UndoCtrlZ(description) : UiText.NothingUndo;

    /// <summary>The change Ctrl+Y would redo, for the tooltip of the button; empty when none.</summary>
    public string RedoDescription => _history.RedoDescription is { } description ? UiText.RedoCtrlY(description) : UiText.NothingRedo;

    /// <summary>
    /// Sets one rule on several items (the selection of the search list). Folders come first,
    /// outer before inner: a folder rule replaces the rules inside the folder, but not the
    /// rules set on the selected items inside it, which are set after it.
    /// </summary>
    /// <returns>The number of items that got the rule.</returns>
    public int ApplyMode(IReadOnlyCollection<RuleTarget> targets, CollectionMode mode)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var ordered = targets
            .Where(target => target.RelativePath.Length > 0)
            .DistinctBy(target => (target.IsDirectory, Path: target.RelativePath.ToUpperInvariant()))
            .OrderBy(target => target.IsDirectory ? 0 : 1)
            .ThenBy(target => target.RelativePath.Count(character => character == '/'))
            .ToList();
        if (ordered.Count == 0)
        {
            return 0;
        }

        // The rules the folders replace, except those of the selected items themselves (set again after them).
        var selected = ordered.Select(target => (target.IsDirectory ? PathRuleKind.Directory : PathRuleKind.File, RuleSet.NormalizeRelativePath(target.RelativePath))).ToHashSet();
        var replaced = _session.Rules.Rules.Count(rule =>
            !selected.Contains((rule.Kind, rule.RelativePath)) &&
            ordered.Any(target => target.IsDirectory && IsInside(rule.RelativePath, RuleSet.NormalizeRelativePath(target.RelativePath))));
        var folders = ordered.Where(target => target.IsDirectory).ToList();
        if (!ConfirmCascade(replaced, folders.Count == 1 ? folders[0].RelativePath : DisplayFormat.Folders(folders.Count)))
        {
            return 0;
        }

        var before = _session.Rules.Rules.ToArray();
        foreach (var target in ordered)
        {
            var kind = target.IsDirectory ? PathRuleKind.Directory : PathRuleKind.File;
            if (target.IsDirectory)
            {
                _session.Rules.RemoveDescendantRules(target.RelativePath);
            }

            _session.Rules.SetRule(target.RelativePath, kind, mode);
        }

        SelectedMode = mode;
        OnRulesChanged(before, ordered.Count == 1 ? $"{Describe(ordered[0])} → {GetModeText(mode)}" : UiText.ItemsToMode(ordered.Count, GetModeText(mode)));
        return ordered.Count;
    }

    /// <summary>Removes the rules set on these items themselves (inherited rules stay).</summary>
    /// <returns>The number of rules removed.</returns>
    public int ResetRules(IReadOnlyCollection<RuleTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var before = _session.Rules.Rules.ToArray();
        var removed = 0;
        foreach (var target in targets)
        {
            if (_session.Rules.RemoveRule(target.RelativePath, target.IsDirectory ? PathRuleKind.Directory : PathRuleKind.File))
            {
                removed++;
            }
        }

        if (removed > 0)
        {
            OnRulesChanged(before, removed == 1 ? UiText.Reset1Rule : UiText.ResetRules(removed));
        }

        return removed;
    }

    /// <summary>
    /// The rule set was replaced (another preset, "Discard", an import, a save): counters and
    /// commands follow, and the undo history starts over — unless the same preset still has
    /// the same rules (a save).
    /// </summary>
    public void OnRulesReplaced()
    {
        var presetId = _session.HasActivePreset ? _session.ActivePreset.Id : (Guid?)null;
        if (presetId != _historyPresetId || !_history.EndsWith(_session.Rules.Rules))
        {
            _history.Reset(_session.Rules.Rules);
            _historyPresetId = presetId;
        }

        UpdateRuleCommands();
    }

    /// <summary>Ctrl+Z: brings back the rules as they were before the last change.</summary>
    [RelayCommand(CanExecute = nameof(CanUndoRuleChange))]
    private void UndoRuleChange()
    {
        if (_history.Undo() is { } change)
        {
            _session.Rules.LoadRules(change.Before);
            ApplyRuleChange();
            _session.StatusText = UiText.Undone(change.Description);
        }
    }

    private bool CanUndoRuleChange() => _history.CanUndo;

    /// <summary>Ctrl+Y (or Ctrl+Shift+Z): makes the last undone change again.</summary>
    [RelayCommand(CanExecute = nameof(CanRedoRuleChange))]
    private void RedoRuleChange()
    {
        if (_history.Redo() is { } change)
        {
            _session.Rules.LoadRules(change.After);
            ApplyRuleChange();
            _session.StatusText = UiText.Redone(change.Description);
        }
    }

    private bool CanRedoRuleChange() => _history.CanRedo;

    /// <summary>Shows the current rules and plan on every node shown and applies the view filters.</summary>
    public void RefreshRulePresentation()
    {
        foreach (var rootNode in RootNodes)
        {
            RefreshRulePresentation(rootNode);
        }

        ApplyFilter();
    }

    [RelayCommand(CanExecute = nameof(CanApplyRule))]
    private void ApplySelectedMode()
    {
        ApplyMode(SelectedMode);
    }

    private bool CanApplyRule()
    {
        return SelectedNode is { IsPlaceholder: false };
    }

    [RelayCommand(CanExecute = nameof(CanResetLocalRule))]
    private void ResetLocalRule()
    {
        ResetLocalRule(SelectedNode);
    }

    private bool CanResetLocalRule()
    {
        return SelectedNode is { IsPlaceholder: false, HasLocalRule: true };
    }

    /// <summary>A mode from the context menu, for <see cref="ContextMenuTarget"/>.</summary>
    [RelayCommand(CanExecute = nameof(HasContextMenuTarget))]
    private void ApplyContextMode(CollectionMode mode)
    {
        if (ContextMenuTarget is { } target)
        {
            ApplyMode(target, mode);
        }
    }

    private bool HasContextMenuTarget()
    {
        return ContextMenuTarget is not null;
    }

    /// <summary>"Reset local rule" of the context menu, for <see cref="ContextMenuTarget"/>.</summary>
    [RelayCommand(CanExecute = nameof(CanResetContextRule))]
    private void ResetContextRule()
    {
        ResetLocalRule(ContextMenuTarget);
    }

    private bool CanResetContextRule()
    {
        return ContextMenuTarget is { HasLocalRule: true };
    }

    private void ApplyMode(FileTreeNode node, CollectionMode mode)
    {
        if (node.IsDirectory && !ConfirmCascade(_session.Rules.CountDescendantRules(node.RelativePath), node.DisplayName))
        {
            return;
        }

        var before = _session.Rules.Rules.ToArray();
        _session.Rules.SetRule(node.RelativePath, GetRuleKind(node), mode);
        var replaced = node.IsDirectory ? _session.Rules.RemoveDescendantRules(node.RelativePath) : 0;

        SelectedMode = mode;
        OnRulesChanged(before, $"{Describe(new RuleTarget(node.RelativePath, node.IsDirectory))} → {GetModeText(mode)}");
        _session.StatusText = node.IsDirectory
            ? UiText.DirectoryRuleAppliedRecursively(node.DisplayName, GetModeText(mode)) + (replaced > 0 ? UiText.RulesInsideReplacedSuffix(replaced) : string.Empty)
            : UiText.FileRuleApplied(node.DisplayName, GetModeText(mode));
    }

    /// <summary>
    /// Asks before a folder rule replaces many rules inside the folder (at least
    /// <see cref="LargeCascadeThreshold"/>); fewer are replaced without a question.
    /// </summary>
    private bool ConfirmCascade(int replacedRules, string folder)
    {
        if (replacedRules < LargeCascadeThreshold)
        {
            return true;
        }

        if (_ui.Dialogs.Confirm(
            UiText.ReplaceRulesInsideFolder,
            UiText.RulesInsideFilesFoldersWillReplaced(replacedRules, folder),
            DialogSeverity.Warning))
        {
            return true;
        }

        _session.StatusText = UiText.FolderRuleWasNotApplied;
        return false;
    }

    private static string Describe(RuleTarget target)
    {
        var name = target.RelativePath[(target.RelativePath.LastIndexOf('/') + 1)..];
        return target.IsDirectory ? UiText.FolderTarget(name) : name;
    }

    private static bool IsInside(string path, string directory)
    {
        return directory.Length == 0 ? path.Length > 0 : path.StartsWith(directory + "/", StringComparison.OrdinalIgnoreCase);
    }

    private void ResetLocalRule(FileTreeNode? node)
    {
        if (node is null || node.IsPlaceholder)
        {
            return;
        }

        var before = _session.Rules.Rules.ToArray();
        if (!_session.Rules.RemoveRule(node.RelativePath, GetRuleKind(node)))
        {
            _session.StatusText = UiText.SelectedItemHasNoLocalRule;
            return;
        }

        OnRulesChanged(before, UiText.ResetRuleOf(Describe(new RuleTarget(node.RelativePath, node.IsDirectory))));
        _session.StatusText = UiText.LocalRuleReset(node.DisplayName);
    }

    /// <summary>A change was made: it is kept for undo and shown.</summary>
    private void OnRulesChanged(IReadOnlyList<PathRule> before, string description)
    {
        _history.Record(before, _session.Rules.Rules, description);
        ApplyRuleChange();
    }

    private void ApplyRuleChange()
    {
        RefreshRulePresentation();
        UpdateRuleCommands();
        RulesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateRuleCommands()
    {
        OnPropertyChanged(nameof(RuleCount));
        OnPropertyChanged(nameof(UndoDescription));
        OnPropertyChanged(nameof(RedoDescription));
        ResetLocalRuleCommand.NotifyCanExecuteChanged();
        ResetContextRuleCommand.NotifyCanExecuteChanged();
        UndoRuleChangeCommand.NotifyCanExecuteChanged();
        RedoRuleChangeCommand.NotifyCanExecuteChanged();
    }

    partial void OnShowFilesChanged(bool value) => ApplyFilter();

    partial void OnShowFoldersChanged(bool value) => ApplyFilter();

    partial void OnShowLocalRulesOnlyChanged(bool value) => ApplyFilter();

    partial void OnShowExcludedOnlyChanged(bool value) => ApplyFilter();

    partial void OnSelectedNodeChanged(FileTreeNode? oldValue, FileTreeNode? newValue)
    {
        if (oldValue is not null && !ReferenceEquals(oldValue, newValue))
        {
            oldValue.IsSelected = false;
        }

        if (newValue is not null && !newValue.IsPlaceholder)
        {
            newValue.IsSelected = true;
            // The rule panel edits rules, so it starts from the rule mode, not from a filter outcome.
            SelectedMode = newValue.RuleMode;
            _session.StatusText = newValue.ToolTipText;
        }

        UpdateSelectedNodeDetails();
    }

    /// <summary>
    /// The language changed: the nodes shown, the details of the selected node and the
    /// undo and redo hints are read again. Descriptions of rule changes made before keep
    /// the language they were made in.
    /// </summary>
    public void RefreshTexts()
    {
        foreach (var rootNode in RootNodes)
        {
            RefreshTexts(rootNode);
        }

        UpdateSelectedNodeDetails();
        OnPropertyChanged(nameof(UndoDescription));
        OnPropertyChanged(nameof(RedoDescription));
    }

    private static void RefreshTexts(FileTreeNode node)
    {
        node.RefreshTexts();
        foreach (var child in node.Children)
        {
            RefreshTexts(child);
        }
    }

    private void UpdateSelectedNodeDetails()
    {
        if (SelectedNode is { IsPlaceholder: false } node)
        {
            var reason = node.PlanReason is null ? string.Empty : UiText.TreeDetailsReason(node.PlanReason);
            SelectedNodeDetails = UiText.TreeDetails(node.RelativePath, node.EffectiveModeText, reason, node.SourceDisplayText, node.StatusText);
        }
        else
        {
            SelectedNodeDetails = NoSelectionDetails;
        }
    }

    /// <summary>Shows the children of <paramref name="node"/> from <paramref name="folder"/>.</summary>
    private void Fill(FileTreeNode node, InventoryFolder folder, InventoryTree tree, GitIgnoreFilter? filter)
    {
        node.Children.ReplaceAll(CreateChildren(folder, tree, filter, existing: null));
        node.Source = (folder, filter);
        node.SetChildrenLoaded();
    }

    /// <summary>
    /// Brings a folder node and the folders shown under it in line with the inventory. A
    /// folder whose content did not change keeps its children as they are; the others keep
    /// the nodes that are still there and get new ones for the rest.
    /// </summary>
    private void Synchronize(FileTreeNode node, InventoryFolder folder, InventoryTree tree, GitIgnoreFilter? filter)
    {
        if (!node.AreChildrenLoaded)
        {
            if (node.IsExpanded && node.IsTraversed)
            {
                Fill(node, folder, tree, filter);
            }
            else
            {
                node.SetChildrenNotLoaded(node.IsTraversed && folder.HasChildren);
            }

            return;
        }

        if (!HasSameContent(node.Source, folder, filter))
        {
            var existing = new Dictionary<(bool IsDirectory, string Name), FileTreeNode>();
            foreach (var child in node.Children)
            {
                if (!child.IsPlaceholder)
                {
                    existing[(child.IsDirectory, child.DisplayName)] = child;
                }
            }

            ApplyChildren(node.Children, CreateChildren(folder, tree, filter, existing));
            node.Source = (folder, filter);
            node.SetChildrenLoaded();
        }

        foreach (var child in node.Children)
        {
            if (child.IsDirectory && !child.IsPlaceholder && tree.TryGetFolder(child.RelativePath, out var childFolder))
            {
                Synchronize(child, childFolder, tree, filter);
            }
        }
    }

    /// <summary>
    /// The children of a folder in tree order, without those hidden by .gitignore. A node in
    /// <paramref name="existing"/> that shows the same entry in the same state is kept; a
    /// folder that has to be replaced passes its expanded and selected state on.
    /// </summary>
    private List<FileTreeNode> CreateChildren(
        InventoryFolder folder,
        InventoryTree tree,
        GitIgnoreFilter? filter,
        Dictionary<(bool IsDirectory, string Name), FileTreeNode>? existing)
    {
        var children = new List<FileTreeNode>(folder.Folders.Count + folder.Files.Count);
        foreach (var subfolder in folder.Folders)
        {
            // The folder itself is shown, so only the child's own patterns are left to check.
            if (filter is not null && filter.IsIgnoredInVisibleFolder(subfolder.RelativePath, isDirectory: true))
            {
                continue;
            }

            var name = subfolder.Name;
            FileTreeNode? kept = null;
            if (existing is not null && existing.TryGetValue((true, name), out kept) && ShowsFolder(kept, subfolder.Entry))
            {
                children.Add(kept);
                continue;
            }

            var node = FileTreeNode.FromDirectory(GetFullPath(tree, subfolder.RelativePath), subfolder.RelativePath, name, subfolder.Entry);
            ApplyRuleResolution(node);
            if (kept is { IsExpanded: true } && node.IsTraversed)
            {
                // Replaces a folder that was open (it became a link, say): it stays open.
                node.IsExpanded = true;
                Fill(node, subfolder, tree, filter);
            }
            else
            {
                node.SetChildrenNotLoaded(node.IsTraversed && subfolder.HasChildren);
            }

            node.IsSelected = kept?.IsSelected ?? false;
            Attach(node);
            children.Add(node);
        }

        foreach (var file in folder.Files)
        {
            if (filter is not null && filter.IsIgnoredInVisibleFolder(file.RelativePath, isDirectory: false))
            {
                continue;
            }

            var name = file.RelativePath[(file.RelativePath.LastIndexOf('/') + 1)..];
            FileTreeNode? kept = null;
            if (existing is not null && existing.TryGetValue((false, name), out kept) && ShowsFile(kept, file))
            {
                children.Add(kept);
                continue;
            }

            var node = FileTreeNode.FromFile(file, name);
            ApplyRuleResolution(node);
            node.IsSelected = kept?.IsSelected ?? false;
            children.Add(node);
        }

        return children;
    }

    /// <summary>Whether the content of the folder (and the filter) is the one the children were read from.</summary>
    private static bool HasSameContent((InventoryFolder? Folder, GitIgnoreFilter? Filter) source, InventoryFolder folder, GitIgnoreFilter? filter)
    {
        if (!ReferenceEquals(source.Filter, filter) || source.Folder is not { } previous)
        {
            return false;
        }

        if (ReferenceEquals(previous, folder))
        {
            return true;
        }

        // An update of the inventory keeps the entries it did not touch (the same objects).
        if (previous.Folders.Count != folder.Folders.Count || previous.Files.Count != folder.Files.Count)
        {
            return false;
        }

        for (var index = 0; index < folder.Folders.Count; index++)
        {
            if (!ReferenceEquals(previous.Folders[index].Entry, folder.Folders[index].Entry) ||
                !string.Equals(previous.Folders[index].RelativePath, folder.Folders[index].RelativePath, StringComparison.Ordinal))
            {
                return false;
            }
        }

        for (var index = 0; index < folder.Files.Count; index++)
        {
            if (!ReferenceEquals(previous.Files[index], folder.Files[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ShowsFolder(FileTreeNode node, DirectoryInventoryEntry? entry)
    {
        return entry is null
            ? node is { IsReparsePoint: false, IsAccessible: true, AccessError: null, IsTraversed: true }
            : node.IsReparsePoint == entry.IsReparsePoint &&
                node.IsAccessible == entry.IsAccessible &&
                string.Equals(node.AccessError, entry.AccessError, StringComparison.Ordinal) &&
                node.IsTraversed == entry.IsTraversed;
    }

    private static bool ShowsFile(FileTreeNode node, FileInventoryEntry entry)
    {
        return node.IsReparsePoint == entry.IsReparsePoint &&
            node.IsAccessible == entry.IsAccessible &&
            string.Equals(node.AccessError, entry.AccessError, StringComparison.Ordinal) &&
            string.Equals(node.FullPath, entry.FullPath, StringComparison.Ordinal);
    }

    /// <summary>
    /// Makes <paramref name="current"/> equal to <paramref name="desired"/>. Both are in tree
    /// order and the nodes kept appear in both, so a few changes are made one by one (the
    /// control keeps its scroll position); many replace the content in one update.
    /// </summary>
    private static void ApplyChildren(BulkObservableCollection<FileTreeNode> current, List<FileTreeNode> desired)
    {
        var desiredNodes = new HashSet<FileTreeNode>(desired, ReferenceEqualityComparer.Instance);
        var removed = current.Count(node => !desiredNodes.Contains(node));
        var added = desired.Count - (current.Count - removed);
        if (removed == 0 && added == 0)
        {
            return;
        }

        if (removed + added > MaxSingleChanges)
        {
            current.ReplaceAll(desired);
            return;
        }

        for (var index = current.Count - 1; index >= 0; index--)
        {
            if (!desiredNodes.Contains(current[index]))
            {
                current.RemoveAt(index);
            }
        }

        for (var index = 0; index < desired.Count; index++)
        {
            if (index >= current.Count || !ReferenceEquals(current[index], desired[index]))
            {
                current.Insert(index, desired[index]);
            }
        }
    }

    /// <summary>
    /// After an update: the selection moves to the node that replaced the selected one, or
    /// is cleared when the item is gone.
    /// </summary>
    private void RestoreSelection()
    {
        if (SelectedNode is not { } selected)
        {
            return;
        }

        var current = FindNode(selected.RelativePath, selected.IsDirectory);
        if (!ReferenceEquals(current, selected))
        {
            SelectedNode = current;
        }
    }

    /// <summary>The node shown for the entry at <paramref name="relativePath"/>, if its folders are expanded far enough.</summary>
    private FileTreeNode? FindNode(string relativePath, bool isDirectory)
    {
        FileTreeNode? node = RootNodes.Count == 1 ? RootNodes[0] : null;
        if (node is null || relativePath.Length == 0)
        {
            return node;
        }

        var segments = relativePath.Split('/');
        for (var index = 0; index < segments.Length && node is not null; index++)
        {
            var wantDirectory = index < segments.Length - 1 || isDirectory;
            var name = segments[index];
            node = node.Children.FirstOrDefault(child => !child.IsPlaceholder && child.IsDirectory == wantDirectory && string.Equals(child.DisplayName, name, StringComparison.Ordinal));
        }

        return node;
    }

    private void Attach(FileTreeNode node)
    {
        node.ExpandedCallback = LoadChildren;
    }

    private static string GetFullPath(InventoryTree tree, string relativePath)
    {
        return Path.Join(tree.Snapshot.RootPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    private void ApplyFilter()
    {
        foreach (var rootNode in RootNodes)
        {
            ApplyFilter(rootNode);
        }
    }

    /// <summary>A node stays visible when it matches every view filter or contains a node that does.</summary>
    private bool ApplyFilter(FileTreeNode node)
    {
        if (node.IsPlaceholder)
        {
            // Only the message under the root while the inventory is read is shown; the
            // placeholder of a folder only gives it an expander.
            node.IsVisible = node.IsReadingInventoryMessage;
            return false;
        }

        var childMatches = false;
        foreach (var child in node.Children)
        {
            childMatches |= ApplyFilter(child);
        }

        var matchesKind = node.IsDirectory ? ShowFolders : ShowFiles;
        var matchesRule = !ShowLocalRulesOnly || node.HasLocalRule;
        var matchesMode = !ShowExcludedOnly || node.EffectiveMode == CollectionMode.Excluded;
        node.IsVisible = (matchesKind && matchesRule && matchesMode) || childMatches;
        return node.IsVisible;
    }

    private void RefreshRulePresentation(FileTreeNode node)
    {
        if (node.IsPlaceholder)
        {
            return;
        }

        ApplyRuleResolution(node);
        foreach (var child in node.Children)
        {
            RefreshRulePresentation(child);
        }
    }

    private void ApplyRuleResolution(FileTreeNode node)
    {
        var resolution = _session.Rules.Resolve(
            node.RelativePath,
            GetRuleKind(node),
            SystemExclusions.IsVcsMetadataPath(node.RelativePath),
            _session.DefaultMode);
        if (!node.IsDirectory && _plan.TryGetItem(node.RelativePath, out var planItem))
        {
            node.ApplyResolution(resolution, planItem.Mode, planItem.Reason);
        }
        else
        {
            node.ApplyResolution(resolution);
        }
    }

    private static PathRuleKind GetRuleKind(FileTreeNode node)
    {
        return node.IsDirectory ? PathRuleKind.Directory : PathRuleKind.File;
    }

    private static string GetModeText(CollectionMode mode)
    {
        return UiText.ModeName(mode);
    }
}
