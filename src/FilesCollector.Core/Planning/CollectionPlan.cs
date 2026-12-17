using FilesCollector.Core.Rules;

namespace FilesCollector.Core.Planning;

/// <summary>What the report would contain, file by file. Immutable; the totals are counted once.</summary>
public sealed class CollectionPlan
{
    public CollectionPlan(IReadOnlyList<CollectionPlanItem> items, IReadOnlyDictionary<string, int> extensionCounts)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(extensionCounts);
        Items = items;
        ExtensionCounts = extensionCounts;
        foreach (var item in items)
        {
            switch (item.Mode)
            {
                case CollectionMode.Full:
                    FullCount++;
                    EstimatedBytes += item.SizeBytes ?? 0;
                    break;
                case CollectionMode.Signatures:
                    SignaturesCount++;
                    EstimatedBytes += item.SizeBytes ?? 0;
                    break;
                case CollectionMode.Listed:
                    ListedCount++;
                    break;
                case CollectionMode.Excluded:
                    ExcludedCount++;
                    break;
            }
        }
    }

    public IReadOnlyList<CollectionPlanItem> Items { get; }

    public IReadOnlyDictionary<string, int> ExtensionCounts { get; }

    public int FullCount { get; }

    public int SignaturesCount { get; }

    public int ListedCount { get; }

    public int ExcludedCount { get; }

    /// <summary>Total size of the files whose content goes into the report (<c>Full</c> and <c>Signatures</c>).</summary>
    public long EstimatedBytes { get; }
}
