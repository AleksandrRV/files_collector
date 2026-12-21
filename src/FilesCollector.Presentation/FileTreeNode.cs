using CommunityToolkit.Mvvm.ComponentModel;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Rules;

namespace FilesCollector.Presentation;

/// <summary>
/// An item of the "File tree" tab: the scan root, a folder or a file of the inventory, or the
/// placeholder that gives a folder whose children are not shown yet its expander.
/// </summary>
/// <remarks>
/// <see cref="IsExpanded"/> and <see cref="IsSelected"/> live here, not in the tree control, so
/// they survive the virtualized control recycling its items and every update of the tree:
/// the tree keeps the nodes that are still there.
/// </remarks>
public sealed partial class FileTreeNode : ObservableObject
{
    /// <summary>Segoe MDL2 Assets glyphs (also in Segoe Fluent Icons on Windows 11).</summary>
    internal const string FolderGlyph = "\uE8B7";
    internal const string FolderOpenGlyph = "\uE838";
    internal const string DocumentGlyph = "\uE8A5";
    internal const string LinkGlyph = "\uE71B";
    internal const string LockGlyph = "\uE72E";

    private FileTreeNode(
        string fullPath,
        string relativePath,
        string displayName,
        EntryKind kind,
        bool isReparsePoint,
        bool isAccessible,
        string? accessError,
        bool isTraversed,
        bool isPlaceholder)
    {
        FullPath = fullPath;
        RelativePath = relativePath;
        DisplayName = displayName;
        Kind = kind;
        IsReparsePoint = isReparsePoint;
        IsAccessible = isAccessible;
        AccessError = accessError;
        IsTraversed = isTraversed;
        IsPlaceholder = isPlaceholder;
    }

    public string FullPath { get; }

    public string RelativePath { get; }

    public string DisplayName { get; }

    public EntryKind Kind { get; }

    public bool IsDirectory => Kind == EntryKind.Directory;

    public bool IsReparsePoint { get; }

    public bool IsAccessible { get; }

    public string? AccessError { get; }

    /// <summary>
    /// For a folder: whether its content is in the inventory. A folder that is not walked
    /// (version control, a link that is not followed, unreadable, too deep) cannot be expanded.
    /// </summary>
    public bool IsTraversed { get; }

    public bool IsPlaceholder { get; }

    /// <summary>The children shown; a single placeholder while they are not (see <see cref="AreChildrenLoaded"/>).</summary>
    public BulkObservableCollection<FileTreeNode> Children { get; } = [];

    /// <summary>Whether <see cref="Children"/> holds the real children (read from the inventory).</summary>
    public bool AreChildrenLoaded { get; private set; }

    /// <summary>Called when the node is expanded (set by the tree that owns it).</summary>
    internal Action<FileTreeNode>? ExpandedCallback { get; set; }

    /// <summary>The inventory folder the children were last read from, and the .gitignore filter applied to them.</summary>
    internal (InventoryFolder? Folder, GitIgnoreFilter? Filter) Source { get; set; }

    [ObservableProperty]
    private bool isExpanded;

    [ObservableProperty]
    private bool isSelected;

    [ObservableProperty]
    private bool isVisible = true;

    [ObservableProperty]
    private CollectionMode effectiveMode = CollectionMode.Full;

    [ObservableProperty]
    private RuleSource ruleSource = RuleSource.Global;

    /// <summary>Mode given by the rules alone (path, inherited, default).</summary>
    [ObservableProperty]
    private CollectionMode ruleMode = CollectionMode.Full;

    /// <summary>
    /// Why the plan gives the file another mode than its rules (hidden file, pattern,
    /// size limit, binary content, ...); <c>null</c> when the rules decide.
    /// </summary>
    [ObservableProperty]
    private string? planReason;

    public bool HasLocalRule => RuleSource == RuleSource.Local;

    /// <summary><c>true</c> when a filter, not a rule, decided the effective mode.</summary>
    public bool IsDecidedByFilter => PlanReason is not null && EffectiveMode != RuleMode;

    /// <summary>Text of the source column: the rule source, or "Filter" when a filter decided.</summary>
    public string SourceDisplayText => IsDecidedByFilter ? "Filter" : RuleSourceText;

    public string EffectiveModeText => EffectiveMode switch
    {
        CollectionMode.Full => "Full",
        CollectionMode.Signatures => "Signatures",
        CollectionMode.Listed => "Listed",
        CollectionMode.Excluded => "Excluded",
        _ => throw new ArgumentOutOfRangeException()
    };

    public string RuleSourceText => RuleSource switch
    {
        RuleSource.System => "System",
        RuleSource.Local => "Local",
        RuleSource.Inherited => "Inherited",
        RuleSource.Global => "Global",
        _ => throw new ArgumentOutOfRangeException()
    };

    public bool IsDimmed => !IsAccessible || IsReparsePoint || IsPlaceholder || EffectiveMode == CollectionMode.Excluded;

    /// <summary>The icon: a glyph of the Segoe MDL2 Assets font; empty for a placeholder.</summary>
    public string IconGlyph =>
        IsPlaceholder ? string.Empty :
        !IsAccessible ? LockGlyph :
        IsReparsePoint ? LinkGlyph :
        !IsDirectory ? DocumentGlyph :
        IsExpanded && AreChildrenLoaded && Children.Count > 0 ? FolderOpenGlyph : FolderGlyph;

    public string StatusText =>
        IsPlaceholder ? "Loading" :
        !IsAccessible ? "Unavailable" :
        IsReparsePoint ? "Reparse point" :
        IsDirectory && !IsTraversed ? "Folder (not read)" :
        IsDirectory ? "Folder" : "File";

    public string ToolTipText => !string.IsNullOrWhiteSpace(AccessError)
        ? $"{FullPath}{Environment.NewLine}{AccessError}"
        : IsReparsePoint
            ? $"{FullPath}{Environment.NewLine}Reparse point (symbolic link or junction); it is traversed only when \"Follow reparse points\" is enabled."
            : IsDirectory && !IsTraversed
                ? SystemExclusions.IsVcsMetadataName(DisplayName)
                    ? $"{FullPath}{Environment.NewLine}Version-control metadata: its content is never read or collected."
                    : $"{FullPath}{Environment.NewLine}Its content is not read: the folder is nested too deep."
                : PlanReason is not null
                    ? $"{FullPath}{Environment.NewLine}{EffectiveModeText}: {PlanReason}"
                    : FullPath;

    public static FileTreeNode CreateRoot(string rootPath)
    {
        return new FileTreeNode(rootPath, string.Empty, rootPath, EntryKind.Directory, false, true, null, true, false);
    }

    public static FileTreeNode FromDirectory(string fullPath, string relativePath, string name, DirectoryInventoryEntry? entry)
    {
        return entry is null
            ? new FileTreeNode(fullPath, relativePath, name, EntryKind.Directory, false, true, null, true, false)
            : new FileTreeNode(fullPath, relativePath, name, EntryKind.Directory, entry.IsReparsePoint, entry.IsAccessible, entry.AccessError, entry.IsTraversed, false);
    }

    public static FileTreeNode FromFile(FileInventoryEntry entry, string name)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new FileTreeNode(entry.FullPath, entry.RelativePath, name, EntryKind.File, entry.IsReparsePoint, entry.IsAccessible, entry.AccessError, false, false);
    }

    /// <param name="text">"Loading..." under a folder; a message under the root while the inventory is read.</param>
    public static FileTreeNode CreatePlaceholder(string text = "Loading...")
    {
        return new FileTreeNode(string.Empty, string.Empty, text, EntryKind.File, false, true, null, false, true);
    }

    /// <summary>
    /// Shows the rule resolution and, for files, the outcome of the plan. The effective
    /// mode is the plan's mode when the file is in the plan, so the tree shows what the
    /// report will contain; otherwise it is the rule mode.
    /// </summary>
    public void ApplyResolution(RuleResolution resolution, CollectionMode? plannedMode = null, string? plannedReason = null)
    {
        RuleMode = resolution.Mode;
        RuleSource = resolution.Source;
        EffectiveMode = plannedMode ?? resolution.Mode;
        PlanReason = plannedMode is null ? null : plannedReason;
        OnPropertyChanged(nameof(EffectiveModeText));
        OnPropertyChanged(nameof(RuleSourceText));
        OnPropertyChanged(nameof(HasLocalRule));
        OnPropertyChanged(nameof(IsDimmed));
        OnPropertyChanged(nameof(IsDecidedByFilter));
        OnPropertyChanged(nameof(SourceDisplayText));
        OnPropertyChanged(nameof(ToolTipText));
    }

    /// <summary>The children are not shown yet: a placeholder gives the folder its expander when it has any.</summary>
    internal void SetChildrenNotLoaded(bool hasChildren, string placeholderText = "Loading...")
    {
        AreChildrenLoaded = false;
        Source = default;
        if (hasChildren)
        {
            if (Children is not [{ IsPlaceholder: true } placeholder] || placeholder.DisplayName != placeholderText)
            {
                Children.ReplaceAll([CreatePlaceholder(placeholderText)]);
            }
        }
        else if (Children.Count > 0)
        {
            Children.ReplaceAll([]);
        }

        OnPropertyChanged(nameof(IconGlyph));
    }

    /// <summary>The real children are shown (<see cref="Children"/> has been filled).</summary>
    internal void SetChildrenLoaded()
    {
        AreChildrenLoaded = true;
        OnPropertyChanged(nameof(IconGlyph));
    }

    partial void OnIsExpandedChanged(bool value)
    {
        if (value)
        {
            ExpandedCallback?.Invoke(this);
        }

        OnPropertyChanged(nameof(IconGlyph));
    }
}
