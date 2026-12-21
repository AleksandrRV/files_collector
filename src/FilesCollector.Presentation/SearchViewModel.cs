using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Rules;
using FilesCollector.Presentation.Localization;
using FilesCollector.Presentation.Services;
using FilesCollector.Presentation.Session;

namespace FilesCollector.Presentation;

/// <summary>The column the search list is sorted by.</summary>
public enum SearchSortColumn
{
    /// <summary>Tree order: a folder, then what is inside it.</summary>
    Path,
    Name,
    Mode,
    Source,
    Size
}

/// <summary>
/// The search of the "File tree" tab: while the search field is not empty, a flat list of
/// every file of the inventory (and, if chosen, every folder) whose path contains the text
/// replaces the tree. Rules are set on the selected rows like on a tree item.
/// </summary>
/// <remarks>
/// <para>
/// The list shows the files of the plan: every file of the inventory except those hidden by
/// .gitignore (which the tree does not show either), with the plan's mode and reason. The
/// search runs over an index of the plan's paths (<see cref="FileSearchIndex"/>); the index
/// is built again only when the set of files changes, not after a rule change.
/// </para>
/// <para>
/// After the rules or the plan change, the rows show their new mode in place: the order and
/// the selection stay. A new search, another sort or another option sorts the list again.
/// "Aa" (match case), "Include folders" and "Full paths" are remembered in the settings.
/// </para>
/// Members are called on the UI thread.
/// </remarks>
public sealed partial class SearchViewModel : ObservableObject, ISearchResultContext, IDisposable
{
    /// <summary>The pause after typing before the search runs.</summary>
    public static readonly TimeSpan DefaultDelay = TimeSpan.FromMilliseconds(200);

    private static string NotReadyMessage => UiText.ListAppearsWhenInventoryScanRoot;
    private static string NothingFoundMessage => UiText.NothingFound;

    private readonly SessionState _session;
    private readonly PlanService _plan;
    private readonly TreeViewModel _tree;
    private readonly SettingsViewModel _settings;
    private readonly IClipboardService _clipboard;
    private readonly IUiDispatcher _dispatcher;
    private FileSearchIndex? _index;
    private CollectionPlan? _indexPlan;
    private string? _indexRoot;
    private string _appliedText = string.Empty;
    private Timer? _delayTimer;
    private int _textVersion;
    private int _version;
    private bool _isDisposed;

    public SearchViewModel(
        SessionState session,
        PlanService plan,
        TreeViewModel tree,
        SettingsViewModel settings,
        UiServices ui)
    {
        ArgumentNullException.ThrowIfNull(ui);
        _session = session;
        _plan = plan;
        _tree = tree;
        _settings = settings;
        _clipboard = ui.Clipboard;
        _dispatcher = ui.Dispatcher;
        _plan.PlanChanged += (_, _) => OnPlanChanged();
        _tree.RulesChanged += (_, _) => OnRulesChanged();
        _settings.PropertyChanged += OnSettingsPropertyChanged;
    }

    /// <summary>
    /// Raised before the rows are replaced by others. A list control may drop a very large
    /// selection here: finding thousands of selected rows again in a new list is slow.
    /// </summary>
    public event EventHandler? ResultsReplacing;

    /// <summary>The pause after typing; tests set it to zero.</summary>
    public TimeSpan Delay { get; set; } = DefaultDelay;

    /// <summary>The text of the search field.</summary>
    [ObservableProperty]
    private string text = string.Empty;

    /// <summary>True while the list replaces the tree (the search field is not empty).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTreeVisible))]
    private bool isActive;

    /// <summary>"Found: 12", with files and folders counted apart when folders are shown, and the selection.</summary>
    [ObservableProperty]
    private string summary = string.Empty;

    /// <summary>Shown instead of the list when it is empty: nothing found, or no inventory yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEmptyMessage))]
    private string emptyMessage = string.Empty;

    public bool IsTreeVisible => !IsActive;

    public bool HasEmptyMessage => EmptyMessage.Length > 0;

    /// <summary>The rows; replaced at once (one reset) by a new search.</summary>
    public BulkObservableCollection<SearchResultItem> Results { get; } = [];

    /// <summary>The rows selected in the list (set by the view, see <see cref="SetSelection"/>).</summary>
    public IReadOnlyList<SearchResultItem> SelectedItems { get; private set; } = [];

    public SearchSortColumn SortColumn { get; private set; } = SearchSortColumn.Path;

    public bool SortDescending { get; private set; }

    int ISearchResultContext.Version => _version;

    bool ISearchResultContext.ShowAbsolutePaths => _settings.SearchShowAbsolutePaths;

    void ISearchResultContext.Describe(SearchResultItem item)
    {
        var kind = item.IsDirectory ? PathRuleKind.Directory : PathRuleKind.File;
        var resolution = _session.Rules.Resolve(item.RelativePath, kind, SystemExclusions.IsVcsMetadataPath(item.RelativePath), _session.DefaultMode);
        if (!item.IsDirectory && _plan.TryGetItem(item.RelativePath, out var planItem))
        {
            item.SetState(_version, resolution, planItem.Mode, planItem.Reason);
        }
        else
        {
            item.SetState(_version, resolution, null, null);
        }
    }

    /// <summary>The view tells which rows are selected.</summary>
    public void SetSelection(IReadOnlyList<SearchResultItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        SelectedItems = items;
        if (items.Count == 1)
        {
            // Like a tree item: the rule panel starts from the rule, the status bar tells the path.
            _tree.SelectedMode = items[0].RuleMode;
            _session.StatusText = items[0].ToolTipText;
        }

        NotifySelectionCommands();
        UpdateSummary();
    }

    /// <summary>Sorts by <paramref name="column"/>; the same column again reverses the order.</summary>
    public void SortBy(SearchSortColumn column)
    {
        SortDescending = column == SortColumn && !SortDescending;
        SortColumn = column;
        OnPropertyChanged(nameof(SortColumn));
        OnPropertyChanged(nameof(SortDescending));
        Refresh(resort: true);
    }

    public void Dispose()
    {
        _isDisposed = true;
        _delayTimer?.Dispose();
    }

    /// <summary>Sets a rule on the selected rows (buttons, context menu, keys 1–4).</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ApplyMode(CollectionMode mode)
    {
        var selected = SelectedItems;
        var count = _tree.ApplyMode(selected.Select(item => item.RuleTarget).ToList(), mode);
        if (count == 0 && selected.Count > 0)
        {
            // The folder rule was declined; the tree said so.
            return;
        }

        var modeName = SearchResultItem.ModeName(mode);
        _session.StatusText = count switch
        {
            0 => UiText.NothingSelected,
            1 when selected[0].IsDirectory => UiText.DirectoryRuleAppliedRecursively(selected[0].Name, modeName),
            1 => UiText.FileRuleApplied(selected[0].Name, modeName),
            _ => UiText.RuleAppliedItems(count, modeName)
        };
    }

    /// <summary>"Apply" of the rule panel: the mode chosen there, on the selected rows.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ApplySelectedMode()
    {
        ApplyMode(_tree.SelectedMode);
    }

    /// <summary>Removes the rules set on the selected rows themselves (key 0).</summary>
    [RelayCommand(CanExecute = nameof(CanResetRules))]
    private void ResetRules()
    {
        var withRule = SelectedItems.Where(item => item.HasLocalRule).ToList();
        var count = _tree.ResetRules(withRule.Select(item => item.RuleTarget).ToList());
        _session.StatusText = count switch
        {
            0 => UiText.SelectedItemsHaveNoRuleTheir,
            1 => UiText.LocalRuleReset(withRule[0].Name),
            _ => UiText.LocalRulesResetItems(count)
        };
    }

    /// <summary>Puts the paths of the selected rows (as shown) on the clipboard, one per line, in tree order.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void CopyPaths()
    {
        var paths = SelectedItems
            .OrderBy(item => item.RelativePath, Comparer<string>.Create(FileSearchIndex.TreeOrder.ComparePaths))
            .Select(item => item.DisplayPath)
            .ToList();
        _session.StatusText = _clipboard.TrySetText(string.Join(Environment.NewLine, paths))
            ? paths.Count == 1 ? UiText.PathCopied(paths[0]) : UiText.PathsCopied(paths.Count)
            : UiText.ClipboardUsedAnotherProgramTryAgain;
    }

    /// <summary>Clears the search field (Esc): the tree comes back as it was.</summary>
    [RelayCommand]
    private void Clear()
    {
        Text = string.Empty;
    }

    private bool HasSelection()
    {
        return SelectedItems.Count > 0;
    }

    private bool CanResetRules()
    {
        return SelectedItems.Any(item => item.HasLocalRule);
    }

    partial void OnTextChanged(string value)
    {
        _delayTimer?.Dispose();
        _delayTimer = null;
        var version = ++_textVersion;
        if (string.IsNullOrWhiteSpace(value) || Delay <= TimeSpan.Zero)
        {
            // Clearing shows the tree at once.
            ApplyText();
            return;
        }

        _delayTimer = new Timer(_ => _dispatcher.Post(() =>
        {
            if (version == _textVersion && !_isDisposed)
            {
                ApplyText();
            }
        }), null, Delay, Timeout.InfiniteTimeSpan);
    }

    private void ApplyText()
    {
        _appliedText = Text;
        IsActive = !string.IsNullOrWhiteSpace(Text);
        Refresh(resort: true);
    }

    private void OnPlanChanged()
    {
        _version++;
        if (IsActive)
        {
            Refresh(resort: false);
        }
    }

    private void OnRulesChanged()
    {
        _version++;
        NotifyRows();
        ResetRulesCommand.NotifyCanExecuteChanged();
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SettingsViewModel.SearchMatchCase):
            case nameof(SettingsViewModel.SearchIncludeFolders):
                Refresh(resort: true);
                break;
            case nameof(SettingsViewModel.SearchShowAbsolutePaths):
                NotifyRows();
                break;
        }
    }

    /// <summary>
    /// The language changed: the summary and the messages are built again and the rows read
    /// their texts again (a search with the same rows only notifies them).
    /// </summary>
    public void RefreshTexts()
    {
        Refresh(resort: false);
    }

    /// <summary>
    /// Searches again. With <paramref name="resort"/> false (the rules or the plan changed) a
    /// list with the same rows keeps its order and only shows the new values.
    /// </summary>
    private void Refresh(bool resort)
    {
        if (!IsActive)
        {
            ReplaceResults([]);
            EmptyMessage = string.Empty;
            UpdateSummary();
            return;
        }

        var index = GetIndex();
        if (index is null)
        {
            ReplaceResults([]);
            EmptyMessage = NotReadyMessage;
            UpdateSummary();
            return;
        }

        // Normalized here: a full path pasted into the field depends on the current scan root.
        var query = FileSearchIndex.NormalizeQuery(_appliedText, _session.ScanRoot);
        var matches = index.Find(query, _settings.SearchMatchCase, _settings.SearchIncludeFolders);
        if (!resort && HaveSameRows(matches, Results))
        {
            NotifyRows();
            ResetRulesCommand.NotifyCanExecuteChanged();
        }
        else
        {
            var sorted = Sort(matches);
            if (!sorted.SequenceEqual(Results))
            {
                ReplaceResults(sorted);
            }
            else
            {
                NotifyRows();
            }
        }

        EmptyMessage = Results.Count == 0 ? NothingFoundMessage : string.Empty;
        UpdateSummary();
    }

    /// <summary>The index of the current plan; built again only for another set of files or another root.</summary>
    private FileSearchIndex? GetIndex()
    {
        var plan = _plan.Current;
        var root = _session.ScanRoot;
        if (plan is null)
        {
            return null;
        }

        if (_index is null || !string.Equals(_indexRoot, root, StringComparison.OrdinalIgnoreCase) ||
            (!ReferenceEquals(_indexPlan, plan) && !_index.HasSameFiles(plan)))
        {
            _index = FileSearchIndex.Create(plan, root, this, _index);
            _indexRoot = root;
        }

        _indexPlan = plan;
        return _index;
    }

    private List<SearchResultItem> Sort(List<SearchResultItem> matches)
    {
        // The matches come in tree order; the stable sorts keep it among equal values.
        IEnumerable<SearchResultItem> sorted = (SortColumn, SortDescending) switch
        {
            (SearchSortColumn.Path, false) => matches,
            (SearchSortColumn.Path, true) => Enumerable.Reverse(matches),
            (SearchSortColumn.Name, false) => matches.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase),
            (SearchSortColumn.Name, true) => matches.OrderByDescending(item => item.Name, StringComparer.OrdinalIgnoreCase),
            (SearchSortColumn.Mode, false) => matches.OrderBy(item => item.EffectiveMode),
            (SearchSortColumn.Mode, true) => matches.OrderByDescending(item => item.EffectiveMode),
            (SearchSortColumn.Source, false) => matches.OrderBy(item => item.SourceText, StringComparer.OrdinalIgnoreCase),
            (SearchSortColumn.Source, true) => matches.OrderByDescending(item => item.SourceText, StringComparer.OrdinalIgnoreCase),
            (SearchSortColumn.Size, false) => matches.OrderBy(item => item.SizeBytes ?? -1),
            (SearchSortColumn.Size, true) => matches.OrderByDescending(item => item.SizeBytes ?? -1),
            _ => matches
        };
        return sorted.ToList();
    }

    private static bool HaveSameRows(List<SearchResultItem> matches, BulkObservableCollection<SearchResultItem> current)
    {
        if (matches.Count != current.Count)
        {
            return false;
        }

        var rows = new HashSet<SearchResultItem>(current, ReferenceEqualityComparer.Instance);
        return matches.TrueForAll(rows.Contains);
    }

    private void ReplaceResults(List<SearchResultItem> rows)
    {
        if (rows.Count == 0 && Results.Count == 0)
        {
            return;
        }

        ResultsReplacing?.Invoke(this, EventArgs.Empty);
        Results.ReplaceAll(rows);
        // Rows that left the list are no longer selected (the list control drops them too).
        if (SelectedItems.Count > 0)
        {
            var rowSet = new HashSet<SearchResultItem>(rows, ReferenceEqualityComparer.Instance);
            SelectedItems = SelectedItems.Where(rowSet.Contains).ToList();
            NotifySelectionCommands();
        }
    }

    private void NotifyRows()
    {
        foreach (var row in Results)
        {
            row.NotifyChanged();
        }
    }

    private void NotifySelectionCommands()
    {
        ApplyModeCommand.NotifyCanExecuteChanged();
        ApplySelectedModeCommand.NotifyCanExecuteChanged();
        ResetRulesCommand.NotifyCanExecuteChanged();
        CopyPathsCommand.NotifyCanExecuteChanged();
    }

    private void UpdateSummary()
    {
        if (!IsActive || EmptyMessage == NotReadyMessage)
        {
            Summary = string.Empty;
            return;
        }

        var found = UiText.FoundCount(Results.Count);
        if (_settings.SearchIncludeFolders)
        {
            var folders = Results.Count(row => row.IsDirectory);
            var files = Results.Count - folders;
            found += $" ({DisplayFormat.Files(files)}, {DisplayFormat.Folders(folders)})";
        }

        Summary = SelectedItems.Count > 1 ? UiText.FoundSelected(found, SelectedItems.Count) : found;
    }
}
