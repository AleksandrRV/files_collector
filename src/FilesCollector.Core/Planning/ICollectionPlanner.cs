using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;

namespace FilesCollector.Core.Planning;

/// <summary>Builds the collection plan from an inventory (see <see cref="CollectionPlanner"/>).</summary>
/// <remarks>
/// Safe to call from a worker thread as long as no caller changes the arguments meanwhile:
/// a background calculation passes copies (<see cref="RuleSet.Clone"/>, <see cref="ScanOptions.Clone"/>).
/// </remarks>
public interface ICollectionPlanner
{
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    CollectionPlan CreatePlan(
        FileInventorySnapshot inventory,
        RuleSet ruleSet,
        IReadOnlyList<ExtensionRule> extensionRules,
        ScanOptions scanOptions,
        GitIgnoreFilter? gitIgnore = null,
        CollectionMode defaultMode = CollectionMode.Full,
        IFileContentProbe? contentProbe = null,
        CancellationToken cancellationToken = default);
}
