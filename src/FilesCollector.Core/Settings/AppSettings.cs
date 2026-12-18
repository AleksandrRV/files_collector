namespace FilesCollector.Core.Settings;

/// <summary>
/// Application-wide settings: they apply to every preset and are not part of a preset.
/// </summary>
public sealed record AppSettings
{
    public static AppSettings Default { get; } = new();

    /// <summary>Whether a <c>manifest.json</c> is written next to each report. Off by default.</summary>
    public bool CreateManifest { get; init; }
}
