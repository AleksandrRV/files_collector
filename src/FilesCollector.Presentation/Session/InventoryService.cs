using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using CommunityToolkit.Mvvm.ComponentModel;
using FilesCollector.Core;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Presets;
using FilesCollector.Infrastructure.Inventory;
using FilesCollector.Presentation.Localization;
using FilesCollector.Presentation.Services;
using Microsoft.Extensions.Logging;

namespace FilesCollector.Presentation.Session;

/// <summary>
/// The file inventory of the scan root: the cache loaded when a root opens, file changes
/// applied path by path as the watcher reports them, walks of the whole root (on command,
/// when changes were lost, periodically if the preset asks) and the status line describing them.
/// </summary>
/// <remarks>
/// <para>
/// Members are called on the UI thread. Walks, updates and cache reads run on worker threads;
/// their results come back through the synchronization context of the caller, always in a
/// later callback (never inside the call that started them, even when the work finished at
/// once), so a caller such as a scan root change completes before any result arrives. Every
/// walk gets a generation number: only the latest one may publish its snapshot, progress or
/// status, so a replaced walk finishes silently.
/// </para>
/// <para>
/// Snapshots are never modified: an update produces a new one, so a plan being calculated on
/// the previous one is not disturbed. Each snapshot comes with its folder index
/// (<see cref="InventoryTree"/>), built on the same worker thread, from which the tree is read. An update computed on a snapshot that has been replaced
/// meanwhile (by a walk) is applied again to the new one. The cache is written a few seconds
/// after the last change, and at once when the window closes.
/// </para>
/// </remarks>
public sealed partial class InventoryService : ObservableObject, IDisposable
{
    /// <summary>Status shown when the scan root is a folder of Files Collector itself.</summary>
    public static string ProgramDirectoryStatus => UiText.InventoryUnavailableFoldersFilesCollectorItself;

    /// <summary>Resume on the caller's context, and in a later callback even when the task has already finished.</summary>
    private const ConfigureAwaitOptions ResumeLater = ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.ForceYielding;

    private readonly IFileInventoryStore _store;
    private readonly IAppPaths _appPaths;
    private readonly IScanRootProvider _scanRootProvider;
    private readonly SessionState _session;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<InventoryService> _logger;
    private readonly InventoryMonitor _monitor;
    private readonly InventoryCacheWriter _cacheWriter;

    // Changed paths not applied yet: they wait while the cache loads, a walk runs or another
    // batch is applied.
    private readonly HashSet<string> _pendingChanges = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _refreshCancellation;
    private CancellationTokenSource? _changesCancellation;
    private int _refreshGeneration;
    private int _rootGeneration;
    private bool _hasRefreshStartedForRoot;
    private bool _isApplyingChanges;
    private bool _isDisposed;

    public InventoryService(
        IFileInventoryStore store,
        IAppPaths appPaths,
        IScanRootProvider scanRootProvider,
        SessionState session,
        IUiDispatcher dispatcher,
        ILogger<InventoryService> logger)
    {
        _store = store;
        _appPaths = appPaths;
        _scanRootProvider = scanRootProvider;
        _session = session;
        _dispatcher = dispatcher;
        _logger = logger;
        _monitor = new InventoryMonitor(logger);
        _monitor.RefreshRequested += OnAutomaticRefreshRequested;
        _monitor.ChangesDetected += OnChangesDetected;
        _cacheWriter = new InventoryCacheWriter(store, logger);
    }

    /// <summary>Raised on the UI thread when a new snapshot of the current root is published.</summary>
    public event EventHandler? SnapshotChanged;

    /// <summary>The latest snapshot; it may still describe a previous root (see <see cref="TryGetCurrentSnapshot"/>).</summary>
    public FileInventorySnapshot? Snapshot { get; private set; }

    /// <summary>The folders of <see cref="Snapshot"/> with their children (see <see cref="TryGetCurrentTree"/>).</summary>
    public InventoryTree? Tree { get; private set; }

    [ObservableProperty]
    private bool isRefreshing;

    /// <summary>True while the inventory cache of the scan root is being read in the background.</summary>
    [ObservableProperty]
    private bool isLoadingCache;

    [ObservableProperty]
    private string status = UiText.InventoryNotLoaded;

    // How Status is built, so a change of the language can build it again.
    private Func<string> _statusSource = () => UiText.InventoryNotLoaded;

    /// <summary>Whether a refresh can start now: the scan root exists, is not a program folder, and no refresh runs.</summary>
    public bool CanRefresh =>
        !IsRefreshing &&
        _session.HasScanRoot &&
        Directory.Exists(_session.ScanRoot) &&
        !_scanRootProvider.IsProgramDirectory(_session.ScanRoot);

    /// <summary>The folder index of the snapshot, if the snapshot describes the current scan root.</summary>
    public bool TryGetCurrentTree([NotNullWhen(true)] out InventoryTree? tree)
    {
        tree = TryGetCurrentSnapshot(out var snapshot) && ReferenceEquals(Tree?.Snapshot, snapshot) ? Tree : null;
        return tree is not null;
    }

    /// <summary>The snapshot, if it describes the current scan root.</summary>
    public bool TryGetCurrentSnapshot([NotNullWhen(true)] out FileInventorySnapshot? snapshot)
    {
        snapshot = Snapshot;
        return snapshot is not null &&
            !string.IsNullOrWhiteSpace(snapshot.RootPath) &&
            _session.IsCurrentRoot(snapshot.RootPath);
    }

    /// <summary>
    /// Starts over for the new scan root (already in <see cref="SessionState.ScanRoot"/>):
    /// drops the previous inventory, watches the root and loads its cache in the background.
    /// When the cache is in (or missing), the inventory is refreshed once, because files may
    /// have changed while the program was closed.
    /// </summary>
    public void OpenRoot()
    {
        var rootPath = _session.ScanRoot;
        ResetForNewRoot();
        var isWatching = _monitor.Start(
            rootPath,
            [_appPaths.ApplicationDirectory, _appPaths.LocalDataDirectory],
            ScanOptions.ToInventoryRefreshInterval(_session.ActivePreset.ScanOptions.InventoryRefreshMinutes));
        if (!isWatching)
        {
            ShowStatus(() => UiText.ChangesFolderCannotDetectedAutomaticallyUse);
        }

        _ = LoadCacheAsync(rootPath, _rootGeneration);
    }

    /// <summary>
    /// The scan root is a folder of Files Collector itself: nothing is watched or walked, and
    /// the inventory of the previous root is dropped.
    /// </summary>
    public void CloseForProgramDirectory()
    {
        ResetForNewRoot();
        ShowStatus(() => ProgramDirectoryStatus);
    }

    /// <summary>
    /// The scan root stays (F5, a preset with the same root). The disk is walked only when
    /// there is no inventory yet, or when the preset follows links differently from it.
    /// </summary>
    public void EnsureCurrent()
    {
        _monitor.SetPeriodicInterval(ScanOptions.ToInventoryRefreshInterval(_session.ActivePreset.ScanOptions.InventoryRefreshMinutes));
        var needsRefresh = Snapshot is { } snapshot
            ? snapshot.FollowsReparsePoints != _session.FollowReparsePoints
            : !IsLoadingCache && !IsRefreshing;
        if (needsRefresh)
        {
            StartRefresh();
        }
    }

    /// <summary>"Follow reparse points" changed: links must be walked (or skipped) by a new refresh.</summary>
    public void OnFollowReparsePointsChanged(bool followReparsePoints)
    {
        if (Snapshot is not null && Snapshot.FollowsReparsePoints != followReparsePoints)
        {
            StartRefresh();
        }
    }

    /// <summary>Changes the period of the background refresh (0 turns it off).</summary>
    public void SetPeriodicInterval(int minutes)
    {
        if (_session.HasScanRoot && !_scanRootProvider.IsProgramDirectory(_session.ScanRoot))
        {
            _monitor.SetPeriodicInterval(ScanOptions.ToInventoryRefreshInterval(minutes));
        }
    }

    /// <summary>Starts a refresh that replaces any refresh still running.</summary>
    public void StartRefresh()
    {
        _ = RefreshAsync(CancellationToken.None);
    }

    /// <summary>Walks the scan root and publishes the result, unless a newer refresh or another root replaced it.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var rootPath = _session.ScanRoot;
        if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
        {
            ShowStatus(() => UiText.InventoryCannotRefreshedBecauseScanRoot);
            return;
        }

        if (_scanRootProvider.IsProgramDirectory(rootPath))
        {
            ShowStatus(() => ProgramDirectoryStatus);
            return;
        }

        _refreshCancellation?.Cancel();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _refreshCancellation = cancellation;
        var generation = ++_refreshGeneration;
        var token = cancellation.Token;
        var stopwatch = Stopwatch.StartNew();
        _hasRefreshStartedForRoot = true;
        _monitor.NotifyRefreshStarted();

        // The walk sees every change made before it starts.
        _pendingChanges.Clear();
        IsRefreshing = true;
        ShowStatus(() => UiText.RefreshingInventory);
        var excludedDirectories = _session.ExcludedDirectories;
        var followReparsePoints = _session.FollowReparsePoints;
        var progress = new Progress<InventoryRefreshProgress>(value =>
        {
            if (generation == _refreshGeneration)
            {
                var (files, directories) = (value.DiscoveredFiles, value.DiscoveredDirectories);
                ShowStatus(() => UiText.InventoryFilesFolders(files, directories));
            }
        });

        try
        {
            var tree = await Task.Run(
                    () => InventoryTree.Build(_store.Refresh(rootPath, excludedDirectories, followReparsePoints, progress, token)),
                    token)
                .ConfigureAwait(ResumeLater);
            if (generation == _refreshGeneration && _session.IsCurrentRoot(rootPath))
            {
                Publish(tree);
            }
        }
        catch (OperationCanceledException)
        {
            if (generation == _refreshGeneration)
            {
                ShowStatus(() => UiText.InventoryRefreshCanceled);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (generation == _refreshGeneration)
            {
                var message = exception.Message;
                ShowStatus(() => UiText.InventoryRefreshFailed(message));
            }

            _logger.LogWarning(exception, "Inventory refresh failed for {RootPath}.", rootPath);
        }
        catch (Exception exception)
        {
            if (generation == _refreshGeneration)
            {
                var message = exception.Message;
                ShowStatus(() => UiText.InventoryRefreshFailedUnexpectedly(message));
            }

            _logger.LogError(exception, "Unexpected inventory refresh failure for {RootPath}.", rootPath);
        }
        finally
        {
            if (generation == _refreshGeneration)
            {
                IsRefreshing = false;
                _refreshCancellation = null;
                _monitor.NotifyRefreshCompleted(stopwatch.Elapsed);
            }

            cancellation.Dispose();
        }

        // Changes that came during the walk may not be in it.
        ProcessPendingChanges();
    }

    /// <summary>Stops watching and refreshing and writes a cache write still waiting; called when the window closes. Calling it again does nothing more.</summary>
    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _rootGeneration++;
        CancelRefresh();
        CancelChanges();
        _monitor.Dispose();
        _cacheWriter.Flush();
        _cacheWriter.Dispose();
    }

    /// <summary>The snapshot becomes the inventory of the root; the cache follows after a pause.</summary>
    private void Publish(InventoryTree tree)
    {
        var snapshot = tree.Snapshot;
        Snapshot = snapshot;
        Tree = tree;
        var fileCount = snapshot.Files.Count;
        ShowStatus(() => UiText.InventoryUpdatedFiles(fileCount));
        SnapshotChanged?.Invoke(this, EventArgs.Empty);
        _cacheWriter.Schedule(snapshot);
    }

    private void OnChangesDetected(object? sender, InventoryChangesEventArgs e)
    {
        // Raised on a timer thread.
        _dispatcher.Post(() =>
        {
            if (_isDisposed)
            {
                return;
            }

            _pendingChanges.UnionWith(e.Paths);
            ProcessPendingChanges();
        });
    }

    /// <summary>
    /// Applies the changed paths to the snapshot in the background, unless they must wait: for
    /// the cache, for a walk (which publishes a newer snapshot first) or for the batch being applied.
    /// </summary>
    private void ProcessPendingChanges()
    {
        if (_isDisposed || _isApplyingChanges || IsRefreshing || IsLoadingCache || _pendingChanges.Count == 0 || !TryGetCurrentSnapshot(out var snapshot))
        {
            return;
        }

        var paths = _pendingChanges.ToArray();
        _pendingChanges.Clear();
        _ = ApplyChangesAsync(snapshot, paths);
    }

    private async Task ApplyChangesAsync(FileInventorySnapshot snapshot, string[] paths)
    {
        _isApplyingChanges = true;
        var rootGeneration = _rootGeneration;
        var cancellation = new CancellationTokenSource();
        _changesCancellation = cancellation;
        var excludedDirectories = _session.ExcludedDirectories;
        FileInventorySnapshot? updated = null;
        InventoryTree? updatedTree = null;
        try
        {
            (updated, updatedTree) = await Task.Run(
                    () =>
                    {
                        var result = _store.ApplyChanges(snapshot, paths, excludedDirectories, cancellation.Token);
                        return (result, ReferenceEquals(result, snapshot) ? null : InventoryTree.Build(result));
                    },
                    cancellation.Token)
                .ConfigureAwait(ResumeLater);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Changes under {RootPath} could not be applied to the inventory; it will be walked.", snapshot.RootPath);
        }
        finally
        {
            cancellation.Dispose();
        }

        if (rootGeneration != _rootGeneration)
        {
            // Another root (or the window closed); its state is not ours to touch.
            return;
        }

        _isApplyingChanges = false;
        _changesCancellation = null;
        if (!ReferenceEquals(Snapshot, snapshot))
        {
            // A walk published a newer snapshot meanwhile: the paths are applied to it again.
            _pendingChanges.UnionWith(paths);
        }
        else if (updated is null)
        {
            StartRefresh();
            return;
        }
        else if (updatedTree is not null)
        {
            Publish(updatedTree);
        }

        ProcessPendingChanges();
    }

    private void CancelChanges()
    {
        _changesCancellation?.Cancel();
        _changesCancellation = null;
        _isApplyingChanges = false;
        _pendingChanges.Clear();
    }

    /// <summary>
    /// Forgets everything that describes the previous root: the snapshot, a running refresh
    /// (its generation becomes stale, so it finishes silently), a pending cache read and the
    /// file system watcher.
    /// </summary>
    /// <summary>The language changed: the status is built again.</summary>
    public void RefreshTexts()
    {
        Status = _statusSource();
    }

    private void ShowStatus(Func<string> source)
    {
        _statusSource = source;
        Status = source();
    }

    private void ResetForNewRoot()
    {
        _rootGeneration++;
        _hasRefreshStartedForRoot = false;
        IsLoadingCache = false;
        CancelRefresh();
        CancelChanges();
        IsRefreshing = false;
        _monitor.Stop();
        Snapshot = null;
        Tree = null;
    }

    private void CancelRefresh()
    {
        _refreshGeneration++;
        _refreshCancellation?.Cancel();
        _refreshCancellation = null;
    }

    private async Task LoadCacheAsync(string rootPath, int rootGeneration)
    {
        IsLoadingCache = true;
        ShowStatus(() => UiText.LoadingInventoryCache);
        InventoryTree? cachedTree = null;
        try
        {
            cachedTree = await Task.Run(() => _store.Load(rootPath) is { } loaded ? InventoryTree.Build(loaded) : null).ConfigureAwait(ResumeLater);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            _logger.LogWarning(exception, "The inventory cache of {RootPath} could not be loaded.", rootPath);
        }

        if (rootGeneration != _rootGeneration)
        {
            // The scan root changed meanwhile; the newer root manages the state.
            return;
        }

        IsLoadingCache = false;
        if (Snapshot is null && cachedTree is not null)
        {
            Snapshot = cachedTree.Snapshot;
            Tree = cachedTree;
            var fileCount = cachedTree.Snapshot.Files.Count;
            ShowStatus(() => UiText.InventoryCacheLoadedFiles(fileCount));
            SnapshotChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (Snapshot is null)
        {
            ShowStatus(() => UiText.InventoryCacheUnavailableRefreshingInventory);
        }

        if (!_hasRefreshStartedForRoot)
        {
            StartRefresh();
        }
        else
        {
            ProcessPendingChanges();
        }
    }

    private void OnAutomaticRefreshRequested(object? sender, InventoryRefreshRequestedEventArgs e)
    {
        // Raised on a timer thread.
        _dispatcher.Post(() =>
        {
            if (!_isDisposed && !IsRefreshing && !IsLoadingCache)
            {
                StartRefresh();
            }
        });
    }
}
