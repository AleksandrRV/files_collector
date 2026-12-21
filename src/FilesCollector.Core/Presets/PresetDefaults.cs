using FilesCollector.Core.Rules;

namespace FilesCollector.Core.Presets;

public static class PresetDefaults
{
    public static readonly Guid DefaultPresetId = new("00000000-0000-0000-0000-000000000001");

    /// <summary>The scan options of a new preset: the defaults with the recommended exclusions (<see cref="RecommendedExclusions"/>).</summary>
    public static ScanOptions CreateScanOptions()
    {
        return new ScanOptions { ExcludePatterns = RecommendedExclusions.CreateList() };
    }

    /// <summary>The "Default" preset of a new installation; an existing one is never changed.</summary>
    public static Preset CreateDefault(DateTimeOffset now)
    {
        return new Preset
        {
            Id = DefaultPresetId,
            Name = "Default",
            CreatedAt = now,
            UpdatedAt = now,
            GlobalMode = CollectionMode.Full,
            ExtensionRules = [],
            PathRules = [],
            ScanOptions = CreateScanOptions()
        };
    }
}
