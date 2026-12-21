namespace FilesCollector.Core.Settings;

/// <summary>
/// Application-wide settings: they apply to every preset and are not part of a preset.
/// </summary>
public sealed record AppSettings
{
    public static AppSettings Default { get; } = new();

    /// <summary>Whether a <c>manifest.json</c> is written next to each report. Off by default.</summary>
    public bool CreateManifest { get; init; }

    /// <summary>
    /// Whether "Copy to clipboard" also saves the report to the outputs folder, like
    /// "Create report". Off by default.
    /// </summary>
    public bool SaveFileWhenCopying { get; init; }

    /// <summary>Whether the ZIP export also puts the Markdown report into the archive. Off by default.</summary>
    public bool IncludeReportInArchive { get; init; }

    public const int DefaultPdfMaxPages = 50;

    public const int MaxPdfMaxPages = 10_000;

    /// <summary>The most pages of a PDF export; the text is made smaller until it fits. 50 by default.</summary>
    public int PdfMaxPages { get; init; } = DefaultPdfMaxPages;

    /// <summary>
    /// Whether a PDF page may be split into columns when the text would otherwise get small
    /// (short lines then fill the width and the font stays larger). On by default.
    /// </summary>
    public bool PdfAllowColumns { get; init; } = true;

    /// <summary>Whether the search of the file tree tells upper and lower case apart (the "Aa" button). Off by default.</summary>
    public bool SearchMatchCase { get; init; }

    /// <summary>Whether the search list shows folders as well as files. Off by default.</summary>
    public bool SearchIncludeFolders { get; init; }

    /// <summary>Whether the search list shows full paths instead of paths from the scan root. Off by default.</summary>
    public bool SearchShowAbsolutePaths { get; init; }

    /// <summary>
    /// Whether every export (report, clipboard, ZIP, PDF, quick report) first checks the files
    /// it would read for secrets and asks what to do with them. On by default.
    /// </summary>
    public bool CheckSecretsBeforeExport { get; init; } = true;

    /// <summary>
    /// The interface language: empty (the default) follows the language of Windows; <c>en</c>
    /// or <c>ru</c> is fixed (see <see cref="Localization.UiCulture"/>). Reports stay English.
    /// </summary>
    public string Language { get; init; } = Localization.UiCulture.SystemLanguage;
}
