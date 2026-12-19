using FilesCollector.Core.Rules;

namespace FilesCollector.Core.Settings;

/// <summary>The quick report as the user left it: the list and the options, kept between runs.</summary>
public sealed record QuickReportState
{
    /// <summary><see cref="Prefix"/>: the prefix chosen in the main window.</summary>
    public const string SameAsMainWindowPrefix = "main";

    /// <summary><see cref="Prefix"/>: no prefix.</summary>
    public const string NoPrefix = "none";

    public static QuickReportState Default { get; } = new();

    /// <summary>The lines: one file or folder per line.</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>The mode of the files: <see cref="CollectionMode.Full"/> (default) or <see cref="CollectionMode.Signatures"/>.</summary>
    public CollectionMode Mode { get; init; } = CollectionMode.Full;

    /// <summary>Whether the files inside a listed folder go through the filters of the preset. On by default.</summary>
    public bool ApplyPresetFilters { get; init; } = true;

    /// <summary><see cref="SameAsMainWindowPrefix"/> (default), <see cref="NoPrefix"/> or the id of a prefix preset.</summary>
    public string Prefix { get; init; } = SameAsMainWindowPrefix;
}
