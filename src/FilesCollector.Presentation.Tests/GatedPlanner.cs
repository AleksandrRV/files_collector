using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FilesCollector.Infrastructure.FileSystem;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// The real planner, held at a gate while <see cref="Close"/> is in effect: a test can keep
/// a plan calculation running for as long as it needs (for example, to cancel an export
/// that waits for the plan) without depending on timing.
/// </summary>
public sealed class GatedPlanner : ICollectionPlanner, IDisposable
{
    private readonly CollectionPlanner _planner = new(new WindowsFileSystem());
    private readonly ManualResetEventSlim _gate = new(initialState: true);

    /// <summary>Calculations started from now on wait until <see cref="Open"/>.</summary>
    public void Close() => _gate.Reset();

    public void Open() => _gate.Set();

    public CollectionPlan CreatePlan(
        FileInventorySnapshot inventory,
        RuleSet ruleSet,
        IReadOnlyList<ExtensionRule> extensionRules,
        ScanOptions scanOptions,
        GitIgnoreFilter? gitIgnore = null,
        CollectionMode defaultMode = CollectionMode.Full,
        IFileContentProbe? contentProbe = null,
        CancellationToken cancellationToken = default)
    {
        _gate.Wait(TimeSpan.FromSeconds(10), CancellationToken.None);
        return _planner.CreatePlan(inventory, ruleSet, extensionRules, scanOptions, gitIgnore, defaultMode, contentProbe, CancellationToken.None);
    }

    public void Dispose()
    {
        _gate.Set();
        _gate.Dispose();
    }
}
