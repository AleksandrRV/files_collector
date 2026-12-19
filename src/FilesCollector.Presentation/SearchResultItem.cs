using System.ComponentModel;
using FilesCollector.Core;
using FilesCollector.Core.Rules;

namespace FilesCollector.Presentation;

/// <summary>
/// A row of the search list: a file of the plan or a folder that holds such files.
/// </summary>
/// <remarks>
/// The name, the paths and the size are fixed. The mode and its source come from the rules
/// and the plan, which change; they are worked out when a row is shown (or the list is
/// sorted by them) and again after each change, so a list of 100 000 rows costs nothing
/// until it is looked at. The same object stands for the same path from one search and one
/// plan to the next, so the selection survives them.
/// </remarks>
public sealed class SearchResultItem : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs AllProperties = new(string.Empty);

    private readonly ISearchResultContext _context;
    private int _version = -1;
    private CollectionMode _ruleMode;
    private RuleSource _ruleSource;
    private CollectionMode _effectiveMode;
    private string? _planReason;

    internal SearchResultItem(ISearchResultContext context, string relativePath, string fullPath, bool isDirectory, long? sizeBytes)
    {
        _context = context;
        RelativePath = relativePath;
        FullPath = fullPath;
        IsDirectory = isDirectory;
        SizeBytes = sizeBytes;
        var separator = relativePath.LastIndexOf('/');
        Name = separator < 0 ? relativePath : relativePath[(separator + 1)..];
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; }

    /// <summary>The name in the list: a folder ends with <c>/</c>.</summary>
    public string DisplayName => IsDirectory ? Name + "/" : Name;

    /// <summary>The path from the scan root, with <c>/</c> (as in the rules and the report).</summary>
    public string RelativePath { get; }

    public string FullPath { get; }

    public bool IsDirectory { get; }

    /// <summary>The size of the file, or of all files of the plan in the folder.</summary>
    public long? SizeBytes { get; internal set; }

    /// <summary>The path shown in the list: from the scan root, or full when the user chose so.</summary>
    public string DisplayPath => _context.ShowAbsolutePaths ? FullPath : RelativePath;

    public string SizeText => SizeBytes is { } size ? DisplayFormat.Size(size) : string.Empty;

    /// <summary>The mode in the report: the plan's for a file, the rules' for a folder.</summary>
    public CollectionMode EffectiveMode
    {
        get
        {
            EnsureCurrent();
            return _effectiveMode;
        }
    }

    /// <summary>The mode given by the rules alone (path, inherited, default).</summary>
    public CollectionMode RuleMode
    {
        get
        {
            EnsureCurrent();
            return _ruleMode;
        }
    }

    public RuleSource RuleSource
    {
        get
        {
            EnsureCurrent();
            return _ruleSource;
        }
    }

    /// <summary>Why the plan gives the file another mode than its rules; null when the rules decide.</summary>
    public string? PlanReason
    {
        get
        {
            EnsureCurrent();
            return _planReason;
        }
    }

    public bool HasLocalRule => RuleSource == RuleSource.Local;

    /// <summary><c>true</c> when a filter (hidden file, pattern, size, binary content, ...), not a rule, decided the mode.</summary>
    public bool IsDecidedByFilter => PlanReason is not null && EffectiveMode != RuleMode;

    public string ModeText => ModeName(EffectiveMode);

    /// <summary>The "Source / reason" column: the rule source, or the reason when a filter decided.</summary>
    public string SourceText => IsDecidedByFilter ? $"Filter: {PlanReason}" : RuleSource switch
    {
        RuleSource.System => "System",
        RuleSource.Local => "Local",
        RuleSource.Inherited => "Inherited",
        RuleSource.Global => "Global",
        _ => RuleSource.ToString()
    };

    public string ToolTipText => IsDecidedByFilter
        ? $"{FullPath}{Environment.NewLine}{ModeText}: {ReasonCodes.Describe(PlanReason)}"
        : FullPath;

    /// <summary>The target of a rule set on this row.</summary>
    public RuleTarget RuleTarget => new(RelativePath, IsDirectory);

    internal static string ModeName(CollectionMode mode)
    {
        return mode switch
        {
            CollectionMode.Full => "Full",
            CollectionMode.Signatures => "Signatures",
            CollectionMode.Listed => "Listed",
            CollectionMode.Excluded => "Excluded",
            _ => mode.ToString()
        };
    }

    /// <summary>Stores the mode and its source as of <paramref name="version"/> of the rules and the plan.</summary>
    internal void SetState(int version, RuleResolution resolution, CollectionMode? plannedMode, string? plannedReason)
    {
        _version = version;
        _ruleMode = resolution.Mode;
        _ruleSource = resolution.Source;
        _effectiveMode = plannedMode ?? resolution.Mode;
        _planReason = plannedMode is null ? null : plannedReason;
    }

    /// <summary>The rules, the plan or the way paths are shown changed: a shown row reads its values again.</summary>
    internal void NotifyChanged()
    {
        PropertyChanged?.Invoke(this, AllProperties);
    }

    private void EnsureCurrent()
    {
        if (_version != _context.Version)
        {
            _context.Describe(this);
        }
    }
}

/// <summary>What a search row needs from its list: the current rules and plan, and how paths are shown.</summary>
internal interface ISearchResultContext
{
    /// <summary>Changes whenever the rules or the plan change.</summary>
    int Version { get; }

    bool ShowAbsolutePaths { get; }

    /// <summary>Works out the mode and source of the row (calls <see cref="SearchResultItem.SetState"/>).</summary>
    void Describe(SearchResultItem item);
}
