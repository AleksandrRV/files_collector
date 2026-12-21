using FilesCollector.Core;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Signatures;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.FileSystem;
using FilesCollector.Infrastructure.Prefixes;
using FilesCollector.Infrastructure.Presets;
using FilesCollector.Infrastructure.Reporting;
using FilesCollector.Infrastructure.Settings;
using FilesCollector.Presentation.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// Creates a <see cref="MainWindowViewModel"/> on real infrastructure in a temporary
/// folder, laid out like the quick start: the application folder lives inside the
/// analysed project, so the project is the default scan root.
/// </summary>
/// <remarks>
/// Create the host inside the test method and dispose it there (<c>using var</c>): it
/// installs a synchronization context that queues every posted callback without running
/// it, so background continuations (inventory refresh, timers, file watcher) run only when
/// a test calls <see cref="RunPostedCallbacksUntil"/>, and the view model is changed by the
/// test thread only. The constructor waits for the inventory cache to load, as the window
/// does a moment after it opens. Dispose restores the previous context.
/// Platform services are test doubles: configure the answers of <see cref="Dialogs"/>,
/// <see cref="PrefixDialogs"/> and <see cref="FilePicker"/> before running a command.
/// </remarks>
public sealed class ViewModelTestHost : IDisposable
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    private readonly SynchronizationContext? _previousContext;
    private readonly QueueingSynchronizationContext _context = new();
    private readonly ServiceProvider _services;

    /// <param name="testDirectory">A new temporary directory.</param>
    /// <param name="inventoryStore">Replaces the stub that returns the inventory of the project.</param>
    /// <param name="waitForInventoryCache">False to return while the cache is still loading.</param>
    /// <param name="planner">Replaces the collection planner (for example, to watch its calls).</param>
    /// <param name="planDelay">The pause before the plan is calculated; zero by default.</param>
    /// <param name="gitIgnoreLoader">Replaces the loader of the .gitignore files (for example, to hold the search).</param>
    /// <param name="gitIgnoreWatcher">Replaces the watcher of the .gitignore files.</param>
    /// <param name="openProjectRoot">
    /// True (the default): the "Default" preset exists with the project as its folder and without
    /// exclude patterns, so the window opens the project and every test file is collected. False:
    /// a new installation (no preset yet: the first-run panel, the recommended exclusions).
    /// </param>
    public ViewModelTestHost(
        string testDirectory,
        Func<string, StubInventoryStore>? inventoryStore = null,
        bool waitForInventoryCache = true,
        ICollectionPlanner? planner = null,
        TimeSpan? planDelay = null,
        FilesCollector.Core.Ignore.IGitIgnoreLoader? gitIgnoreLoader = null,
        FilesCollector.Core.Ignore.IGitIgnoreWatcher? gitIgnoreWatcher = null,
        IReadOnlyList<ISignatureExtractor>? signatureExtractors = null,
        bool openProjectRoot = true,
        IScanRootProvider? scanRootProvider = null)
    {
        _previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_context);

        ProjectRoot = Path.GetFullPath(Path.Combine(testDirectory, "project"));
        ApplicationDirectory = Path.Combine(ProjectRoot, "files-collector");
        Directory.CreateDirectory(ApplicationDirectory);
        var sourceFile = Path.Combine(ProjectRoot, "src", "Program.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(sourceFile)!);
        File.WriteAllText(sourceFile, "class Program { }\n");

        AppPaths = new AppPaths(Path.Combine(ApplicationDirectory, "FilesCollector.exe"), Path.Combine(testDirectory, "local"));
        var fileSystem = new WindowsFileSystem();
        Inventory = inventoryStore?.Invoke(ProjectRoot) ?? new StubInventoryStore(CreateProjectSnapshot(ProjectRoot));
        ContentProbe = new SampledFileContentProbe();
        PresetRepository = new JsonPresetRepository(AppPaths, NullLogger<JsonPresetRepository>.Instance);
        // A second host on the same directory is a restart: the saved preset stays as it is.
        if (openProjectRoot && string.IsNullOrEmpty(PresetRepository.Get(PresetDefaults.DefaultPresetId)?.ScanRootPath))
        {
            var preset = PresetDefaults.CreateDefault(DateTimeOffset.Now);
            preset.ScanRootPath = ProjectRoot;
            preset.ScanOptions.ExcludePatterns = [];
            PresetRepository.Save(preset);
        }

        _services = TestComposition.Build(new PresentationDependencies(
            AppPaths,
            fileSystem,
            Inventory,
            new MarkdownReportWriter(AppPaths, new SystemClock(), signatureExtractors ?? Array.Empty<ISignatureExtractor>()),
            PresetRepository,
            new JsonAppSessionStore(AppPaths),
            new JsonPrefixPresetRepository(AppPaths, NullLogger<JsonPrefixPresetRepository>.Instance),
            ContentProbe,
            new UiServices(Dialogs, FilePicker, Shell, Clipboard, new TestUiDispatcher(_context)),
            PrefixDialogs,
            planner,
            GitIgnoreLoader: gitIgnoreLoader,
            GitIgnoreWatcher: gitIgnoreWatcher,
            ScanRootProvider: scanRootProvider),
            planDelay);
        ViewModel = _services.GetRequiredService<MainWindowViewModel>();
        PlanService = _services.GetRequiredService<FilesCollector.Presentation.Session.PlanService>();
        Session = _services.GetRequiredService<FilesCollector.Presentation.Session.SessionState>();
        if (waitForInventoryCache)
        {
            RunPostedCallbacksUntil(() => !ViewModel.Inventory.IsLoadingCache);
            WaitForPlan();
        }
    }

    /// <summary>
    /// Runs queued callbacks until the plan reflects every change made so far (the plan is
    /// calculated in the background after each change).
    /// </summary>
    public void WaitForPlan()
    {
        RunPostedCallbacksUntil(() => !ViewModel.Plan.IsRecalculating && !ViewModel.Filters.GitIgnore.IsLoading);
    }

    public string ProjectRoot { get; }

    public string ApplicationDirectory { get; }

    public AppPaths AppPaths { get; }

    public StubInventoryStore Inventory { get; }

    public JsonPresetRepository PresetRepository { get; }

    public SampledFileContentProbe ContentProbe { get; }

    public MainWindowViewModel ViewModel { get; }

    public FilesCollector.Presentation.Session.PlanService PlanService { get; }

    public FilesCollector.Presentation.Session.SessionState Session { get; }

    /// <summary>The thread that plays the UI thread: the one that created the host.</summary>
    public int UiThreadId { get; } = Environment.CurrentManagedThreadId;

    /// <summary>Dialogs of the main view model (presets, reports, errors).</summary>
    public TestDialogService Dialogs { get; } = new();

    /// <summary>Dialogs of the prefix presets view model.</summary>
    public TestDialogService PrefixDialogs { get; } = new();

    public TestFilePickerService FilePicker { get; } = new();

    public TestShellService Shell { get; } = new();

    public TestClipboardService Clipboard { get; } = new();

    /// <summary>A service of the composition, for example <see cref="ReportClipboard"/> to change its limits.</summary>
    public T GetService<T>()
        where T : notnull
    {
        return _services.GetRequiredService<T>();
    }

    public void Dispose()
    {
        // Disposes the view model and the services, as the application does at exit.
        _services.Dispose();
        SynchronizationContext.SetSynchronizationContext(_previousContext);
    }

    /// <summary>
    /// Runs queued callbacks on the test thread, as the UI thread would, until
    /// <paramref name="condition"/> holds. Fails after <see cref="WaitLimit"/>.
    /// </summary>
    public void RunPostedCallbacksUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + WaitLimit;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The expected state was not reached.");
            }

            if (!_context.TryRunNext())
            {
                Thread.Sleep(10);
            }
        }
    }

    /// <summary>Runs queued callbacks on the test thread for <paramref name="duration"/>, as an idle UI thread would.</summary>
    public void RunPostedCallbacksFor(TimeSpan duration)
    {
        var deadline = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < deadline)
        {
            if (!_context.TryRunNext())
            {
                Thread.Sleep(5);
            }
        }
    }

    /// <summary>Runs the callbacks queued so far on the test thread.</summary>
    public void RunPendingCallbacks()
    {
        while (_context.TryRunNext())
        {
        }
    }

    public static FileInventorySnapshot CreateProjectSnapshot(string projectRoot)
    {
        return new FileInventorySnapshot
        {
            RootPath = projectRoot,
            Files = [new FileInventoryEntry(Path.Combine(projectRoot, "src", "Program.cs"), "src/Program.cs", ".cs", 18, false, false, true, null)],
            ExtensionCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [".cs"] = 1 }
        };
    }

    public class StubInventoryStore : IFileInventoryStore
    {
        private readonly FileInventorySnapshot _snapshot;

        public StubInventoryStore(FileInventorySnapshot snapshot)
        {
            _snapshot = snapshot;
        }

        /// <summary>Roots passed to Load (called on a worker thread).</summary>
        public System.Collections.Concurrent.ConcurrentQueue<string> LoadedRoots { get; } = new();

        /// <summary>Roots passed to Refresh (called on a worker thread).</summary>
        public System.Collections.Concurrent.ConcurrentQueue<string> RefreshedRoots { get; } = new();

        /// <summary>The followReparsePoints argument of every Refresh call (called on a worker thread).</summary>
        public System.Collections.Concurrent.ConcurrentQueue<bool> RefreshFollowArguments { get; } = new();

        /// <summary>The paths of every ApplyChanges call (called on a worker thread).</summary>
        public System.Collections.Concurrent.ConcurrentQueue<IReadOnlyCollection<string>> AppliedChanges { get; } = new();

        /// <summary>Snapshots passed to Save (called on a timer or the closing thread).</summary>
        public System.Collections.Concurrent.ConcurrentQueue<FileInventorySnapshot> SavedSnapshots { get; } = new();

        public virtual FileInventorySnapshot? Load(string rootPath)
        {
            LoadedRoots.Enqueue(rootPath);
            return string.Equals(rootPath, _snapshot.RootPath, StringComparison.OrdinalIgnoreCase) ? _snapshot : null;
        }

        public virtual void Save(FileInventorySnapshot snapshot)
        {
            SavedSnapshots.Enqueue(snapshot);
        }

        /// <summary>Records the paths; the snapshot stays as it is.</summary>
        public virtual FileInventorySnapshot ApplyChanges(FileInventorySnapshot snapshot, IReadOnlyCollection<string> changedPaths, IReadOnlyCollection<string>? excludedDirectories, CancellationToken cancellationToken)
        {
            AppliedChanges.Enqueue(changedPaths);
            return snapshot;
        }

        public virtual FileInventorySnapshot Refresh(string rootPath, IReadOnlyCollection<string>? excludedDirectories, bool followReparsePoints, IProgress<InventoryRefreshProgress>? progress, CancellationToken cancellationToken)
        {
            RefreshedRoots.Enqueue(rootPath);
            RefreshFollowArguments.Enqueue(followReparsePoints);
            return string.Equals(rootPath, _snapshot.RootPath, StringComparison.OrdinalIgnoreCase)
                ? _snapshot
                : new FileInventorySnapshot { RootPath = rootPath };
        }
    }

    /// <summary>Queues posted callbacks; the test decides when they run.</summary>
    private sealed class QueueingSynchronizationContext : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _callbacks = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            _callbacks.Enqueue((d, state));
        }

        public override SynchronizationContext CreateCopy()
        {
            return this;
        }

        public bool TryRunNext()
        {
            if (!_callbacks.TryDequeue(out var item))
            {
                return false;
            }

            item.Callback(item.State);
            return true;
        }
    }
}
