using CommunityToolkit.Mvvm.ComponentModel;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Presets;
using FilesCollector.Presentation.Localization;
using FilesCollector.Presentation.Services;
using Microsoft.Extensions.Logging;

namespace FilesCollector.Presentation.Session;

/// <summary>
/// The ignore rules of the active preset for the current scan root: finds and reads the
/// files, keeps <see cref="SessionState.GitIgnoreFilter"/> up to date and watches the files.
/// </summary>
/// <remarks>
/// <para>
/// A load has two parts in automatic mode. The files of the root and of the folders above
/// it (a handful of small files) are read at once on the UI thread, so the tree and the plan
/// never use the rules of a previous root. The folders inside the root are searched for
/// further .gitignore files in the background; their rules follow when the search ends.
/// </para>
/// <para>
/// An edit of a watched file, a new or deleted .gitignore inside the root and a new
/// inventory (folders may have been moved) load the rules again after a short pause. The
/// filter is replaced, and <see cref="FilterChanged"/> raised, only when the rules differ.
/// </para>
/// <para>Everything runs on the UI thread except the search, which works on copies.</para>
/// </remarks>
public sealed partial class GitIgnoreService : ObservableObject, IDisposable
{
    public static readonly TimeSpan DefaultChangeDelay = TimeSpan.FromMilliseconds(300);

    private readonly IGitIgnoreLoader _loader;
    private readonly IGitIgnoreWatcher _watcher;
    private readonly SessionState _session;
    private readonly UiServices _ui;
    private readonly ILogger<GitIgnoreService> _logger;
    private CancellationTokenSource? _loadCancellation;
    private IDisposable? _watch;
    private Timer? _changeTimer;
    private TaskCompletionSource _loaded = CreateCompleted();
    private int _version;
    private string? _appliedRoot;
    private bool _isDisposed;

    public GitIgnoreService(
        IGitIgnoreLoader loader,
        IGitIgnoreWatcher watcher,
        SessionState session,
        InventoryService inventory,
        UiServices ui,
        ILogger<GitIgnoreService> logger)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        _loader = loader;
        _watcher = watcher;
        _session = session;
        _ui = ui;
        _logger = logger;
        // A new inventory may follow folders that were moved or deleted with their .gitignore.
        inventory.SnapshotChanged += (_, _) =>
        {
            if (Current?.Mode == GitIgnoreMode.Auto)
            {
                ScheduleReload();
            }
        };
    }

    /// <summary>Raised on the UI thread after <see cref="SessionState.GitIgnoreFilter"/> was replaced by different rules.</summary>
    public event EventHandler? FilterChanged;

    /// <summary>The folders inside the root are being searched for .gitignore files.</summary>
    [ObservableProperty]
    private bool isLoading;

    /// <summary>What is applied, for example "Using: .gitignore (+3 nested)".</summary>
    [ObservableProperty]
    private string statusText = UiText.GitignoreRulesWillAppliedOnceScan;

    /// <summary>Every file read, one per line (for a tooltip).</summary>
    [ObservableProperty]
    private string sourcesText = string.Empty;

    // How the two texts above are built, so a change of the language can build them again.
    private Func<string> _statusSource = () => UiText.GitignoreRulesWillAppliedOnceScan;
    private Func<string> _sourcesSource = () => string.Empty;

    /// <summary>The result of the last load.</summary>
    public GitIgnoreLoadResult? Current { get; private set; }

    /// <summary>The pause between a change of a file and the new load; tests make it short.</summary>
    public TimeSpan ChangeDelay { get; set; } = DefaultChangeDelay;

    /// <summary>
    /// Loads the rules for the active preset and the current root again: after the root,
    /// the preset or its .gitignore setting changed, or on F5. Called on the UI thread.
    /// </summary>
    public void Reload()
    {
        Start();
    }

    /// <summary>Completes when no load is running or waiting (the report uses the latest rules).</summary>
    public Task WaitUntilLoadedAsync(CancellationToken cancellationToken)
    {
        return _loaded.Task.WaitAsync(cancellationToken);
    }

    public void Dispose()
    {
        _isDisposed = true;
        _loadCancellation?.Cancel();
        _loadCancellation?.Dispose();
        _loadCancellation = null;
        _changeTimer?.Dispose();
        _changeTimer = null;
        StopWatching();
        _loaded.TrySetResult();
    }

    private void Start()
    {
        if (_isDisposed)
        {
            return;
        }

        var version = ++_version;
        _loadCancellation?.Cancel();
        _loadCancellation?.Dispose();
        _loadCancellation = null;
        _changeTimer?.Dispose();
        _changeTimer = null;

        if (!_session.HasScanRoot || !_session.HasActivePreset)
        {
            StopWatching();
            Apply(GitIgnoreLoadResult.None(GitIgnoreMode.Off), string.Empty, isSearching: false);
            ShowStatus(() => UiText.GitignoreRulesWillAppliedOnceScan);
            Complete();
            return;
        }

        var root = _session.ScanRoot;
        var options = _session.ActivePreset.ScanOptions;
        var request = new GitIgnoreLoadRequest(root, options.GitIgnoreMode, options.GitIgnorePath, _session.ExcludedDirectories.ToArray(), IncludeNested: false);
        var quick = LoadSafely(request, CancellationToken.None);
        if (request.Mode != GitIgnoreMode.Auto)
        {
            IsLoading = false;
            Apply(quick, root, isSearching: false);
            Watch(quick, root);
            Complete();
            return;
        }

        // Automatic rules of the same root stay until the search ends (the tree is not
        // rebuilt twice); a new root or a new mode shows its first rules at once.
        if (Current is { Mode: GitIgnoreMode.Auto } current && IsAppliedRoot(root))
        {
            ShowStatus(() => Describe(current, root, isSearching: true));
        }
        else
        {
            Apply(quick, root, isSearching: true);
        }

        IsLoading = true;
        if (_loaded.Task.IsCompleted)
        {
            _loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        var cancellation = new CancellationTokenSource();
        _loadCancellation = cancellation;
        _ = SearchNestedAsync(version, request with { IncludeNested = true }, root, cancellation.Token);
    }

    private async Task SearchNestedAsync(int version, GitIgnoreLoadRequest request, string root, CancellationToken cancellationToken)
    {
        GitIgnoreLoadResult result;
        try
        {
            // Resumes on the UI thread.
            result = await Task.Run(() => LoadSafely(request, cancellationToken), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (version != _version || _isDisposed)
        {
            return;
        }

        IsLoading = false;
        Apply(result, root, isSearching: false);
        Watch(result, root);
        Complete();
    }

    private GitIgnoreLoadResult LoadSafely(GitIgnoreLoadRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return _loader.Load(request, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _logger.LogWarning(exception, "The .gitignore rules for {RootPath} could not be loaded.", request.RootPath);
            return GitIgnoreLoadResult.None(request.Mode, UiText.GitignoreRulesCouldNotLoaded(exception.Message));
        }
    }

    /// <summary>Shows <paramref name="result"/>; replaces the filter when the rules differ.</summary>
    private void Apply(GitIgnoreLoadResult result, string root, bool isSearching)
    {
        var isChanged = Current is null || Current.Signature != result.Signature || !IsAppliedRoot(root);
        Current = result;
        _appliedRoot = root;
        ShowStatus(() => Describe(result, root, isSearching));
        _sourcesSource = () => string.Join(Environment.NewLine, result.Sources.Select(source =>
            UiText.GitIgnoreSourceRules(ToDisplayPath(source.FilePath, root), DescribeKind(source.Kind), source.RuleCount)));
        SourcesText = _sourcesSource();
        if (isChanged)
        {
            _session.GitIgnoreFilter = result.Filter;
            FilterChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The language changed: the status and the list of files are built again.</summary>
    public void RefreshTexts()
    {
        StatusText = _statusSource();
        SourcesText = _sourcesSource();
    }

    private void ShowStatus(Func<string> source)
    {
        _statusSource = source;
        StatusText = source();
    }

    private bool IsAppliedRoot(string root)
    {
        return _appliedRoot is not null && (_appliedRoot.Length == 0 ? root.Length == 0 : root.Length > 0 && FilePaths.AreSame(_appliedRoot, root));
    }

    private void Watch(GitIgnoreLoadResult result, string root)
    {
        StopWatching();
        if (result.Mode == GitIgnoreMode.Off || root.Length == 0)
        {
            return;
        }

        try
        {
            _watch = _watcher.Watch(root, result.Mode == GitIgnoreMode.Auto, result.WatchedFiles, OnFileChanged);
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "The .gitignore files of {RootPath} cannot be watched; F5 reloads them.", root);
        }
    }

    private void StopWatching()
    {
        _watch?.Dispose();
        _watch = null;
    }

    /// <summary>Called by the watcher on any thread.</summary>
    private void OnFileChanged()
    {
        _ui.Dispatcher.Post(ScheduleReload);
    }

    /// <summary>A burst of changes (an editor saving, a checkout) loads the rules once, after a pause.</summary>
    private void ScheduleReload()
    {
        if (_isDisposed)
        {
            return;
        }

        // The report waits for the rules that are about to change.
        if (_loaded.Task.IsCompleted)
        {
            _loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        _changeTimer?.Dispose();
        _changeTimer = new Timer(_ => _ui.Dispatcher.Post(Start), null, ChangeDelay, Timeout.InfiniteTimeSpan);
    }

    private void Complete()
    {
        _loaded.TrySetResult();
    }

    private static TaskCompletionSource CreateCompleted()
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.SetResult();
        return source;
    }

    /// <summary>"Using: .gitignore (+3 nested), .git/info/exclude — 42 rule(s)".</summary>
    internal static string Describe(GitIgnoreLoadResult result, string root, bool isSearching)
    {
        switch (result.Mode)
        {
            case GitIgnoreMode.Off:
                return UiText.OffNoGitignoreRulesApplied;
            case GitIgnoreMode.Custom:
                return result.Problem
                    ?? (result.Sources.Count == 0
                        ? UiText.NoGitignoreFileChosen
                        : UiText.GitIgnoreUsing(ToDisplayPath(result.Sources[0].FilePath, root), result.RuleCount));
        }

        var nested = result.Sources.Count(source => source.Kind == GitIgnoreSourceKind.Nested);
        var above = result.Sources.Count(source => source.Kind == GitIgnoreSourceKind.Ancestor);
        var parts = new List<string>();
        var extras = new List<string>();
        if (nested > 0)
        {
            extras.Add(UiText.GitIgnoreNested(nested));
        }

        if (above > 0)
        {
            extras.Add(UiText.GitIgnoreAboveRoot(above));
        }

        if (result.Sources.Any(source => source.Kind == GitIgnoreSourceKind.Root))
        {
            parts.Add(extras.Count > 0 ? UiText.GitIgnoreRootWithExtras(string.Join(", ", extras)) : ".gitignore");
        }
        else if (extras.Count > 0)
        {
            parts.Add(UiText.GitIgnoreFilesWithExtras(string.Join(", ", extras).Replace("+", string.Empty, StringComparison.Ordinal)));
        }

        if (result.Sources.Any(source => source.Kind == GitIgnoreSourceKind.InfoExclude))
        {
            parts.Add(".git/info/exclude");
        }

        var text = parts.Count == 0
            ? (isSearching ? UiText.AutoLookingGitignoreFiles : UiText.AutoNoGitignoreFilesFound)
            : UiText.GitIgnoreUsing(string.Join(", ", parts), result.RuleCount);
        if (parts.Count > 0 && isSearching)
        {
            text += UiText.GitIgnoreLookingNested;
        }

        return result.Problem is null ? text : UiText.GitIgnoreSomeUnreadable(text);
    }

    private static string DescribeKind(GitIgnoreSourceKind kind)
    {
        return kind switch
        {
            GitIgnoreSourceKind.Root => UiText.GitIgnoreKindScanRoot,
            GitIgnoreSourceKind.Nested => UiText.GitIgnoreKindInside,
            GitIgnoreSourceKind.Ancestor => UiText.GitIgnoreKindAbove,
            GitIgnoreSourceKind.InfoExclude => UiText.GitIgnoreKindRepositoryExclude,
            _ => UiText.GitIgnoreKindChosen
        };
    }

    /// <summary>Relative to the root with "/" ("src/.gitignore", "../.gitignore"); absolute on another drive.</summary>
    private static string ToDisplayPath(string path, string root)
    {
        if (root.Length == 0)
        {
            return path;
        }

        var relative = Path.GetRelativePath(root, path);
        return Path.IsPathRooted(relative) ? path : relative.Replace('\\', '/');
    }
}
