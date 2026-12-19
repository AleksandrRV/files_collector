using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Rules;
using FilesCollector.Presentation.Session;

namespace FilesCollector.Presentation;

/// <summary>
/// The "File tree" tab and the rule panel under it: the lazily loaded folder tree of the
/// scan root, its view filters, and the path rules set on its items (also for the search
/// list, see <see cref="SearchViewModel"/>).
/// </summary>
/// <remarks>
/// Every node shows the rule that applies to it and, for a file in the plan, the plan's
/// mode and reason, so the tree agrees with the statistics and the report. The search does
/// not filter the tree: while it is active a flat list replaces the tree, which keeps its
/// expanded folders for when the search is cleared.
/// </remarks>
public sealed partial class TreeViewModel : ObservableObject
{
    private const string NoSelectionDetails = "Select a file or folder to view details.";

    private readonly IFileSystem _fileSystem;
    private readonly SessionState _session;
    private readonly PlanService _plan;

    public TreeViewModel(IFileSystem fileSystem, SessionState session, PlanService plan)
    {
        _fileSystem = fileSystem;
        _session = session;
        _plan = plan;
        _plan.PlanChanged += (_, _) => RefreshRulePresentation();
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

    /// <summary>Shows the scan root (from the session) as a new tree with its first level loaded.</summary>
    public void Load()
    {
        SelectedNode = null;
        RootNodes.Clear();
        var rootNode = FileTreeNode.CreateRoot(_session.ScanRoot);
        ApplyRuleResolution(rootNode);
        RootNodes.Add(rootNode);
        LoadChildren(rootNode);
    }

    /// <summary>Removes every node, for example while the scan root changes.</summary>
    public void Clear()
    {
        RootNodes.Clear();
        SelectedNode = null;
    }

    /// <summary>
    /// Loads the tree again from the first level, so that already expanded folders reflect
    /// new .gitignore rules or a different link setting. Does nothing while no tree is shown
    /// or the scan root is gone.
    /// </summary>
    public void Rebuild()
    {
        if (RootNodes.Count == 0 || !_session.HasScanRoot || !Directory.Exists(_session.ScanRoot))
        {
            return;
        }

        Load();
    }

    /// <summary>Reads the children of a folder the first time it is expanded.</summary>
    public void LoadChildren(FileTreeNode? node)
    {
        var followReparsePoints = _session.FollowReparsePoints;
        if (node is null || !node.IsDirectory || !node.IsAccessible || (node.IsReparsePoint && !followReparsePoints) || node.AreChildrenLoaded)
        {
            return;
        }

        var result = _fileSystem.GetChildren(node.FullPath, _session.ExcludedDirectories);
        node.Children.Clear();
        node.MarkChildrenLoaded();

        var gitIgnoreFilter = _session.GitIgnoreFilter;
        foreach (var entry in result.Entries)
        {
            var childRelativePath = _session.GetRelativePath(entry.FullPath);
            if (gitIgnoreFilter is not null && gitIgnoreFilter.IsIgnored(childRelativePath, entry.Kind == EntryKind.Directory))
            {
                continue;
            }

            var child = FileTreeNode.FromEntry(entry, childRelativePath);
            ApplyRuleResolution(child);
            if (child.IsDirectory && child.IsAccessible && (!child.IsReparsePoint || followReparsePoints))
            {
                child.MarkChildrenUnloaded(allowReparsePoint: followReparsePoints);
            }

            node.Children.Add(child);
        }

        if (!result.IsSuccessful)
        {
            node.MarkUnavailable(result.ErrorMessage ?? "The directory could not be read.");
            _session.StatusText = $"Directory read failed: {node.FullPath}";
            return;
        }

        ApplyFilter();
        _session.StatusText = $"Loaded {node.Children.Count} item(s) from {node.FullPath}";
    }

    /// <summary>Sets a rule on the selected item; a folder rule replaces the rules inside the folder.</summary>
    public void ApplyMode(CollectionMode mode)
    {
        if (!CanApplyRule())
        {
            return;
        }

        var node = SelectedNode!;
        _session.Rules.SetRule(node.RelativePath, GetRuleKind(node), mode);
        if (node.IsDirectory)
        {
            _session.Rules.RemoveDescendantRules(node.RelativePath);
        }

        SelectedMode = mode;
        OnRulesChanged();
        _session.StatusText = node.IsDirectory
            ? $"Directory rule applied recursively: {node.DisplayName} → {GetModeText(mode)}"
            : $"File rule applied: {node.DisplayName} → {GetModeText(mode)}";
    }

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
        OnRulesChanged();
        return ordered.Count;
    }

    /// <summary>Removes the rules set on these items themselves (inherited rules stay).</summary>
    /// <returns>The number of rules removed.</returns>
    public int ResetRules(IReadOnlyCollection<RuleTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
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
            OnRulesChanged();
        }

        return removed;
    }

    /// <summary>The rule set was replaced (another preset): counters and commands follow.</summary>
    public void OnRulesReplaced()
    {
        OnPropertyChanged(nameof(RuleCount));
        ResetLocalRuleCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Shows the current rules and plan on every loaded node and applies the view filters.</summary>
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
        if (SelectedNode is null)
        {
            return;
        }

        if (!_session.Rules.RemoveRule(SelectedNode.RelativePath, GetRuleKind(SelectedNode)))
        {
            _session.StatusText = "The selected item has no local rule.";
            return;
        }

        OnRulesChanged();
        _session.StatusText = $"Local rule reset: {SelectedNode.DisplayName}";
    }

    private bool CanResetLocalRule()
    {
        return SelectedNode is { IsPlaceholder: false, HasLocalRule: true };
    }

    private void OnRulesChanged()
    {
        RefreshRulePresentation();
        OnRulesReplaced();
        RulesChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnShowFilesChanged(bool value) => ApplyFilter();

    partial void OnShowFoldersChanged(bool value) => ApplyFilter();

    partial void OnShowLocalRulesOnlyChanged(bool value) => ApplyFilter();

    partial void OnShowExcludedOnlyChanged(bool value) => ApplyFilter();

    partial void OnSelectedNodeChanged(FileTreeNode? value)
    {
        if (value is not null && !value.IsPlaceholder)
        {
            // The rule panel edits rules, so it starts from the rule mode, not from a filter outcome.
            SelectedMode = value.RuleMode;
            _session.StatusText = value.ToolTipText;
            var reason = value.PlanReason is null ? string.Empty : $"{Environment.NewLine}Reason: {value.PlanReason}";
            SelectedNodeDetails = $"Path: {value.RelativePath}{Environment.NewLine}Mode: {value.EffectiveModeText}{reason}{Environment.NewLine}Source: {value.SourceDisplayText}{Environment.NewLine}Status: {value.StatusText}";
        }
        else
        {
            SelectedNodeDetails = NoSelectionDetails;
        }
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
            node.IsVisible = false;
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
        return mode switch
        {
            CollectionMode.Full => "Full",
            CollectionMode.Signatures => "Signatures",
            CollectionMode.Listed => "Listed",
            CollectionMode.Excluded => "Excluded",
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
        };
    }
}
