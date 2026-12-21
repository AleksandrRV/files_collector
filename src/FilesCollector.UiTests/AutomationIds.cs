namespace FilesCollector.UiTests;

/// <summary>
/// The automation ids the UI tests look for (<c>AutomationProperties.AutomationId</c>, or the
/// <c>x:Name</c> of the element, which WPF uses when no id is set). Ids do not change with the
/// interface language, unlike the names.
/// </summary>
/// <remarks>
/// The Presentation tests compile this file too and check that every id exists exactly once in
/// the window markup, so a renamed element breaks a quick test on Linux, not only the UI tests.
/// </remarks>
internal static class AutomationIds
{
    // Main window.
    public const string MainWindow = "MainWindow";
    public const string CreateReportButton = "CreateReportButton";
    public const string CopyToClipboardButton = "CopyToClipboardButton";
    public const string ZipArchiveButton = "ZipArchiveButton";
    public const string PdfButton = "PdfButton";
    public const string QuickReportButton = "QuickReportButton";
    public const string LanguageButton = "LanguageButton";
    public const string ThemeToggleButton = "ThemeToggleButton";
    public const string StatusText = "StatusTextBlock";
    public const string GenerationStatus = "GenerationStatus";
    public const string FileTreeTab = "FileTreeTab";
    public const string FileTree = "FileTree";
    public const string SearchBox = "SearchBox";
    public const string SearchResultsGrid = "SearchResultsGrid";
    public const string SearchRuleExcluded = "SearchRuleExcluded";
    public const string PreviewTab = "PreviewTab";
    public const string HistoryTab = "HistoryTab";
    public const string HistoryGrid = "HistoryGrid";
    public const string SettingsTab = "SettingsTab";
    public const string NewPresetButton = "NewPresetButton";

    // The dialog for a name (set in TextInputDialog.cs: the dialog has no markup).
    public const string TextInputDialog = "TextInputDialog";

    // Quick report window.
    public const string QuickReportWindow = "QuickReportWindow";
    public const string QuickReportText = "LinesBox";
    public const string QuickReportLines = "QuickReportLines";
    public const string QuickReportSummary = "QuickReportSummary";
    public const string QuickCreateReportButton = "QuickCreateReportButton";
    public const string QuickPdfButton = "QuickPdfButton";
    public const string QuickCloseButton = "QuickCloseButton";

    /// <summary>Every id above, for the check against the markup.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        MainWindow, CreateReportButton, CopyToClipboardButton, ZipArchiveButton, PdfButton, QuickReportButton, LanguageButton,
        ThemeToggleButton, StatusText, GenerationStatus, FileTreeTab, FileTree, SearchBox, SearchResultsGrid, SearchRuleExcluded,
        PreviewTab, HistoryTab, HistoryGrid, SettingsTab, NewPresetButton, QuickReportWindow, QuickReportText, QuickReportLines, QuickReportSummary,
        QuickCreateReportButton, QuickPdfButton, QuickCloseButton
    ];

    /// <summary>The ids set in code, for windows built without markup.</summary>
    public static IReadOnlyList<string> SetInCode { get; } = [TextInputDialog];
}
