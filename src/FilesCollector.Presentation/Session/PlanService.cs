using System.Diagnostics.CodeAnalysis;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Rules;
using Microsoft.Extensions.Logging;

namespace FilesCollector.Presentation.Session;

/// <summary>
/// The collection plan of the current inventory under the active preset: what the report
/// would contain, file by file. The tree, the statistics, the formats table, the preview and
/// report generation all show this one plan.
/// </summary>
/// <remarks>
/// <see cref="Recalculate"/> runs on the UI thread. Afterwards the content of files the
/// plan would render is checked in the background (binary files become <c>Listed</c>, as in
/// the report); when that finishes, the plan is recalculated once more.
/// </remarks>
public sealed class PlanService : IDisposable
{
    private readonly CollectionPlanner _planner;
    private readonly IFileContentProbe _contentProbe;
    private readonly SessionState _session;
    private readonly InventoryService _inventory;
    private readonly ILogger<PlanService> _logger;
    private Dictionary<string, CollectionPlanItem> _itemsByPath = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _contentProbeCancellation;
    private bool _isDisposed;

    public PlanService(
        CollectionPlanner planner,
        IFileContentProbe contentProbe,
        SessionState session,
        InventoryService inventory,
        ILogger<PlanService> logger)
    {
        _planner = planner;
        _contentProbe = contentProbe;
        _session = session;
        _inventory = inventory;
        _logger = logger;
        _inventory.SnapshotChanged += (_, _) => Recalculate();
    }

    /// <summary>Raised on the UI thread after every recalculation, including one that leaves no plan.</summary>
    public event EventHandler? PlanChanged;

    /// <summary>
    /// The plan, or <see langword="null"/> while there is no inventory of the current scan
    /// root: then nothing (report, preview) may use data that belongs to another root.
    /// </summary>
    public CollectionPlan? Current { get; private set; }

    /// <summary>Files whose content is still being checked in the background.</summary>
    public int PendingContentChecks { get; private set; }

    /// <summary>The plan item of a file, by its path relative to the scan root.</summary>
    public bool TryGetItem(string relativePath, [NotNullWhen(true)] out CollectionPlanItem? item)
    {
        return _itemsByPath.TryGetValue(relativePath, out item);
    }

    public void Recalculate()
    {
        if (!_session.HasActivePreset || !_inventory.TryGetCurrentSnapshot(out var snapshot))
        {
            Current = null;
            _itemsByPath = new Dictionary<string, CollectionPlanItem>(StringComparer.OrdinalIgnoreCase);
            CancelContentCheck();
            PendingContentChecks = 0;
            PlanChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var preset = _session.ActivePreset;
        var plan = _planner.CreatePlan(
            snapshot,
            _session.Rules,
            preset.ExtensionRules,
            preset.ScanOptions,
            _session.GitIgnoreFilter,
            preset.GlobalMode,
            _contentProbe);
        Current = plan;
        _itemsByPath = plan.Items.ToDictionary(item => item.RelativePath, StringComparer.OrdinalIgnoreCase);
        PendingContentChecks = ScheduleContentCheck(plan);
        PlanChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Stops the background content check; no new one starts afterwards.</summary>
    public void Dispose()
    {
        _isDisposed = true;
        CancelContentCheck();
    }

    private void CancelContentCheck()
    {
        _contentProbeCancellation?.Cancel();
        _contentProbeCancellation = null;
    }

    /// <summary>
    /// Starts a background content check of the files the plan would render
    /// (<c>Full</c>/<c>Signatures</c>) and whose content is not known yet. Returns the
    /// number of files to check.
    /// </summary>
    private int ScheduleContentCheck(CollectionPlan plan)
    {
        var pending = plan.Items
            .Where(item => item.Mode is CollectionMode.Full or CollectionMode.Signatures &&
                _contentProbe.TryGetCachedIsBinary(item.FullPath, item.SizeBytes) is null)
            .Select(item => (item.FullPath, item.SizeBytes))
            .ToArray();
        CancelContentCheck();
        if (pending.Length == 0 || _isDisposed)
        {
            return 0;
        }

        var cancellation = new CancellationTokenSource();
        _contentProbeCancellation = cancellation;
        _ = CheckContentAsync(pending, cancellation);
        return pending.Length;
    }

    private async Task CheckContentAsync((string FullPath, long? SizeBytes)[] files, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            // ForceYielding: even a check that finished at once must not recalculate the plan
            // inside the recalculation that scheduled it.
            await Task.Run(() =>
            {
                foreach (var (fullPath, sizeBytes) in files)
                {
                    token.ThrowIfCancellationRequested();
                    _contentProbe.ProbeIsBinary(fullPath, sizeBytes);
                }
            }, token).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.ForceYielding);

            // Only the latest check recalculates the plan; every checked file is cached now,
            // so the recalculation does not schedule another check for them.
            if (ReferenceEquals(_contentProbeCancellation, cancellation))
            {
                _contentProbeCancellation = null;
                Recalculate();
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
}
