using System.Diagnostics.CodeAnalysis;
using CommunityToolkit.Mvvm.ComponentModel;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FilesCollector.Presentation.Services;
using Microsoft.Extensions.Logging;

namespace FilesCollector.Presentation.Session;

/// <summary>
/// The collection plan of the current inventory under the active preset: what the report
/// would contain, file by file. The tree, the statistics, the formats table, the preview and
/// report generation all show this one plan.
/// </summary>
/// <remarks>
/// <para>
/// The plan is never calculated on the UI thread. <see cref="Invalidate"/> says the inputs
/// changed; after a short pause (<see cref="Delay"/>, so a burst of changes leads to one
/// calculation) the inputs are copied and the plan is calculated on a worker thread. A new
/// change cancels a calculation still running; only the result of the latest one is
/// published, on the UI thread, followed by <see cref="PlanChanged"/>.
/// <see cref="IsCalculating"/> is true from the change until that result is in.
/// </para>
/// <para>
/// Without an inventory of the current scan root there is no plan: that is published at
/// once, so nothing (report, preview) can use the plan of another root. After a plan is
/// published, the content of files it would render is checked in the background (binary
/// files become <c>Listed</c>, as in the report), and the plan is calculated once more.
/// </para>
/// Members are called on the UI thread.
/// </remarks>
public sealed partial class PlanService : ObservableObject, IDisposable
{
    /// <summary>The pause after a change before the plan is calculated.</summary>
    public static readonly TimeSpan DefaultDelay = TimeSpan.FromMilliseconds(150);

    /// <summary>Resume on the UI thread, in a later callback even when the work has finished already.</summary>
    private const ConfigureAwaitOptions ResumeLater = ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.ForceYielding;

    private readonly ICollectionPlanner _planner;
    private readonly IFileContentProbe _contentProbe;
    private readonly SessionState _session;
    private readonly InventoryService _inventory;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<PlanService> _logger;
    private Dictionary<string, CollectionPlanItem> _itemsByPath = new(StringComparer.OrdinalIgnoreCase);
    private Timer? _delayTimer;
    private CancellationTokenSource? _calculationCancellation;
    private CancellationTokenSource? _contentProbeCancellation;
    private TaskCompletionSource _idle = CreateCompletedSignal();
    private int _requestedVersion;
    private bool _isDisposed;

    public PlanService(
        ICollectionPlanner planner,
        IFileContentProbe contentProbe,
        SessionState session,
        InventoryService inventory,
        IUiDispatcher dispatcher,
        ILogger<PlanService> logger)
    {
        _planner = planner;
        _contentProbe = contentProbe;
        _session = session;
        _inventory = inventory;
        _dispatcher = dispatcher;
        _logger = logger;
        _inventory.SnapshotChanged += (_, _) => Invalidate();
    }

    /// <summary>Raised on the UI thread when a plan (or the lack of one) is published.</summary>
    public event EventHandler? PlanChanged;

    /// <summary>The pause after a change; tests set it to zero.</summary>
    public TimeSpan Delay { get; set; } = DefaultDelay;

    /// <summary>
    /// The latest published plan, or <see langword="null"/> while there is no inventory of
    /// the current scan root. During <see cref="IsCalculating"/> it is the previous plan of
    /// the same root.
    /// </summary>
    public CollectionPlan? Current { get; private set; }

    /// <summary>Files whose content is still being checked in the background.</summary>
    public int PendingContentChecks { get; private set; }

    /// <summary>True from a change of the inputs until the plan that reflects it is published.</summary>
    [ObservableProperty]
    private bool isCalculating;

    /// <summary>The plan item of a file, by its path relative to the scan root.</summary>
    public bool TryGetItem(string relativePath, [NotNullWhen(true)] out CollectionPlanItem? item)
    {
        return _itemsByPath.TryGetValue(relativePath, out item);
    }

    /// <summary>The inputs changed (inventory, preset, rules, scan root): the plan is calculated again soon.</summary>
    public void Invalidate()
    {
        if (_isDisposed)
        {
            return;
        }

        var version = ++_requestedVersion;
        if (!_session.HasActivePreset || !_inventory.TryGetCurrentSnapshot(out _))
        {
            // Nothing to calculate: the lack of a plan is published at once.
            CancelPendingWork();
            Publish(version, null, new Dictionary<string, CollectionPlanItem>(StringComparer.OrdinalIgnoreCase), []);
            return;
        }

        BeginCalculating();
        _delayTimer?.Dispose();
        _delayTimer = new Timer(_ => _dispatcher.Post(() => StartCalculation(version)), null, Delay, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// The plan for the inputs as they are now: a change still waiting for its pause is
    /// calculated at once, and the call returns when the plan is published.
    /// </summary>
    public async Task<CollectionPlan?> GetUpToDatePlanAsync(CancellationToken cancellationToken)
    {
        if (_delayTimer is not null)
        {
            _delayTimer.Dispose();
            _delayTimer = null;
            StartCalculation(_requestedVersion);
        }

        while (IsCalculating && !_isDisposed)
        {
            await _idle.Task.WaitAsync(cancellationToken).ConfigureAwait(ResumeLater);
        }

        return Current;
    }

    /// <summary>Stops the calculation and the content check; nothing new starts afterwards.</summary>
    public void Dispose()
    {
        _isDisposed = true;
        CancelPendingWork();
        _contentProbeCancellation?.Cancel();
        _contentProbeCancellation = null;
        _idle.TrySetResult();
    }

    private static TaskCompletionSource CreateCompletedSignal()
    {
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        signal.SetResult();
        return signal;
    }

    private void BeginCalculating()
    {
        if (!IsCalculating)
        {
            _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            IsCalculating = true;
        }
    }

    private void CancelPendingWork()
    {
        _delayTimer?.Dispose();
        _delayTimer = null;
        _calculationCancellation?.Cancel();
        _calculationCancellation = null;
    }

    /// <summary>Copies the inputs (on the UI thread) and calculates the plan on a worker thread.</summary>
    private void StartCalculation(int version)
    {
        if (_isDisposed || version != _requestedVersion)
        {
            // A newer change restarted the pause; its own calculation follows.
            return;
        }

        _delayTimer?.Dispose();
        _delayTimer = null;
        if (!_session.HasActivePreset || !_inventory.TryGetCurrentSnapshot(out var snapshot))
        {
            Invalidate();
            return;
        }

        _calculationCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _calculationCancellation = cancellation;
        var preset = _session.ActivePreset;
        var inputs = new PlanInputs(
            snapshot,
            _session.Rules.Clone(),
            preset.ExtensionRules.ToArray(),
            preset.ScanOptions.Clone(),
            _session.GitIgnoreFilter,
            preset.GlobalMode);
        _ = CalculateAsync(version, inputs, cancellation);
    }

    private async Task CalculateAsync(int version, PlanInputs inputs, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            var result = await Task.Run(() => Calculate(inputs, token), token).ConfigureAwait(ResumeLater);
            if (!token.IsCancellationRequested)
            {
                Publish(version, result.Plan, result.ItemsByPath, result.FilesToCheck);
            }
        }
        catch (OperationCanceledException)
        {
            // A newer change replaced this calculation.
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "The collection plan could not be calculated.");
            if (!token.IsCancellationRequested)
            {
                // Better no plan than a stale one: the report cannot be created from it.
                Publish(version, null, new Dictionary<string, CollectionPlanItem>(StringComparer.OrdinalIgnoreCase), []);
            }
        }
        finally
        {
            if (ReferenceEquals(_calculationCancellation, cancellation))
            {
                _calculationCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    /// <summary>Runs on a worker thread; touches nothing but its copied inputs.</summary>
    private PlanResult Calculate(PlanInputs inputs, CancellationToken cancellationToken)
    {
        var plan = _planner.CreatePlan(
            inputs.Snapshot,
            inputs.Rules,
            inputs.ExtensionRules,
            inputs.Options,
            inputs.GitIgnore,
            inputs.DefaultMode,
            _contentProbe,
            cancellationToken);
        var itemsByPath = new Dictionary<string, CollectionPlanItem>(plan.Items.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var item in plan.Items)
        {
            itemsByPath[item.RelativePath] = item;
        }

        // Files the report would render whose content is not known yet.
        var filesToCheck = plan.Items
            .Where(item => item.Mode is CollectionMode.Full or CollectionMode.Signatures &&
                _contentProbe.TryGetCachedIsBinary(item.FullPath, item.SizeBytes) is null)
            .Select(item => (item.FullPath, item.SizeBytes))
            .ToArray();
        return new PlanResult(plan, itemsByPath, filesToCheck);
    }

    private void Publish(int version, CollectionPlan? plan, Dictionary<string, CollectionPlanItem> itemsByPath, (string FullPath, long? SizeBytes)[] filesToCheck)
    {
        if (_isDisposed || version != _requestedVersion)
        {
            return;
        }

        Current = plan;
        _itemsByPath = itemsByPath;
        PendingContentChecks = StartContentCheck(filesToCheck);
        IsCalculating = false;
        PlanChanged?.Invoke(this, EventArgs.Empty);
        _idle.TrySetResult();
    }

    /// <summary>Checks the content of the files in the background; the plan is calculated again afterwards.</summary>
    private int StartContentCheck((string FullPath, long? SizeBytes)[] files)
    {
        _contentProbeCancellation?.Cancel();
        _contentProbeCancellation = null;
        if (files.Length == 0)
        {
            return 0;
        }

        var cancellation = new CancellationTokenSource();
        _contentProbeCancellation = cancellation;
        _ = CheckContentAsync(files, cancellation);
        return files.Length;
    }

    private async Task CheckContentAsync((string FullPath, long? SizeBytes)[] files, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            await Task.Run(() =>
            {
                foreach (var (fullPath, sizeBytes) in files)
                {
                    token.ThrowIfCancellationRequested();
                    _contentProbe.ProbeIsBinary(fullPath, sizeBytes);
                }
            }, token).ConfigureAwait(ResumeLater);

            // Only the latest check asks for a new plan; every checked file is cached now, so
            // that plan does not schedule another check for them.
            if (ReferenceEquals(_contentProbeCancellation, cancellation))
            {
                _contentProbeCancellation = null;
                Invalidate();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "The file content check failed.");
        }
        finally
        {
            cancellation.Dispose();
        }
    }

    /// <summary>Copies of everything the planner reads, taken on the UI thread.</summary>
    private sealed record PlanInputs(
        FileInventorySnapshot Snapshot,
        RuleSet Rules,
        IReadOnlyList<ExtensionRule> ExtensionRules,
        ScanOptions Options,
        GitIgnoreFilter? GitIgnore,
        CollectionMode DefaultMode);

    private sealed record PlanResult(
        CollectionPlan Plan,
        Dictionary<string, CollectionPlanItem> ItemsByPath,
        (string FullPath, long? SizeBytes)[] FilesToCheck);
}
