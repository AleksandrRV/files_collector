using System.ComponentModel.DataAnnotations;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using FilesCollector.Core.Localization;
using FilesCollector.Core.Settings;
using FilesCollector.Presentation.Localization;
using FilesCollector.Presentation.Session;
using Microsoft.Extensions.Logging;

namespace FilesCollector.Presentation;

/// <summary>
/// The "Settings" tab: application-wide settings. They apply to every preset, are saved
/// as soon as they change and never make a preset dirty.
/// </summary>
/// <remarks>
/// A number out of range is shown as an error next to its field and not applied: the last
/// valid value stays in use and stored.
/// </remarks>
public sealed partial class SettingsViewModel : ObservableValidator
{
    public const int PdfMaxPagesLimit = AppSettings.MaxPdfMaxPages;

    private readonly IAppSettingsStore _store;
    private readonly SessionState _session;
    private readonly ILogger<SettingsViewModel> _logger;
    private AppSettings _settings;

    public SettingsViewModel(IAppSettingsStore store, SessionState session, ILogger<SettingsViewModel> logger)
    {
        _store = store;
        _session = session;
        _logger = logger;
        _settings = store.LoadSettings();
        createManifest = _settings.CreateManifest;
        saveFileWhenCopying = _settings.SaveFileWhenCopying;
        includeReportInArchive = _settings.IncludeReportInArchive;
        pdfMaxPages = _settings.PdfMaxPages;
        pdfAllowColumns = _settings.PdfAllowColumns;
        searchMatchCase = _settings.SearchMatchCase;
        searchIncludeFolders = _settings.SearchIncludeFolders;
        searchShowAbsolutePaths = _settings.SearchShowAbsolutePaths;
        checkSecretsBeforeExport = _settings.CheckSecretsBeforeExport;
        language = UiCulture.SupportedLanguages.Contains(_settings.Language) ? _settings.Language : UiCulture.SystemLanguage;
        LanguageOptions = [.. new[] { UiCulture.SystemLanguage }.Concat(UiCulture.SupportedLanguages).Select(value => new LanguageOption(value, () => SystemLanguage))];
    }

    /// <summary>
    /// The language of Windows, which the interface follows when <see cref="Language"/> is
    /// empty. Read once: the culture of the process when the application starts.
    /// </summary>
    internal CultureInfo WindowsUiCulture { get; set; } = CultureInfo.CurrentUICulture;

    /// <summary>The language the "Windows language" choice gives: <c>ru</c> for a Russian Windows, <c>en</c> for any other.</summary>
    public string SystemLanguage => UiCulture.Resolve(UiCulture.SystemLanguage, WindowsUiCulture);

    /// <summary>The choices of "Interface language": the language of Windows, English, Russian.</summary>
    public IReadOnlyList<LanguageOption> LanguageOptions { get; }

    /// <summary>
    /// The interface language as stored: empty (the default) follows Windows, <c>en</c> or
    /// <c>ru</c> are fixed. A change switches the interface at once.
    /// </summary>
    [ObservableProperty]
    private string language;

    /// <summary>
    /// Raised after a change of <see cref="Language"/> switched the interface to another
    /// language; the window reads its texts again.
    /// </summary>
    public event EventHandler? InterfaceLanguageChanged;

    /// <summary>The language changed: the names of the choices are read again.</summary>
    public void RefreshTexts()
    {
        foreach (var option in LanguageOptions)
        {
            option.RefreshTexts();
        }
    }

    /// <summary>The most pages of a PDF export (50 by default); the text is made smaller until it fits.</summary>
    [ObservableProperty]
    [Range(1, PdfMaxPagesLimit, ErrorMessageResourceType = typeof(UiText), ErrorMessageResourceName = nameof(UiText.NumberOutOfRangePages))]
    private int pdfMaxPages;

    /// <summary>Whether a PDF page may be split into columns when the text gets small. On by default.</summary>
    [ObservableProperty]
    private bool pdfAllowColumns;

    /// <summary>
    /// Whether a <c>manifest.json</c> (the list of files with sizes, modes and SHA-256) is
    /// written next to each report. Off by default: most users need only the report.
    /// </summary>
    [ObservableProperty]
    private bool createManifest;

    /// <summary>Whether "Copy to clipboard" also saves the report to the outputs folder. Off by default.</summary>
    [ObservableProperty]
    private bool saveFileWhenCopying;

    /// <summary>Whether the ZIP export also puts the Markdown report into the archive. Off by default.</summary>
    [ObservableProperty]
    private bool includeReportInArchive;

    /// <summary>Whether the file search tells upper and lower case apart ("Aa" next to the search field). Off by default.</summary>
    [ObservableProperty]
    private bool searchMatchCase;

    /// <summary>Whether the search list shows folders as well as files. Off by default.</summary>
    [ObservableProperty]
    private bool searchIncludeFolders;

    /// <summary>Whether the search list shows full paths instead of paths from the scan root. Off by default.</summary>
    [ObservableProperty]
    private bool searchShowAbsolutePaths;

    /// <summary>
    /// Whether every export first checks the files it would read for secrets (keys, tokens,
    /// passwords) and asks what to do with them. On by default.
    /// </summary>
    [ObservableProperty]
    private bool checkSecretsBeforeExport;

    /// <summary>The settings as they apply now, saved or not.</summary>
    public AppSettings Current => _settings;

    partial void OnLanguageChanged(string value)
    {
        // A value the list does not offer is ignored.
        if (value is null || (value != UiCulture.SystemLanguage && !UiCulture.SupportedLanguages.Contains(value)))
        {
            return;
        }

        Save(_settings with { Language = value });
        if (UiCulture.Set(UiCulture.Resolve(value, WindowsUiCulture)))
        {
            InterfaceLanguageChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    partial void OnCreateManifestChanged(bool value)
    {
        Save(_settings with { CreateManifest = value });
    }

    partial void OnSaveFileWhenCopyingChanged(bool value)
    {
        Save(_settings with { SaveFileWhenCopying = value });
    }

    partial void OnIncludeReportInArchiveChanged(bool value)
    {
        Save(_settings with { IncludeReportInArchive = value });
    }

    partial void OnPdfMaxPagesChanged(int value)
    {
        ValidateProperty(value, nameof(PdfMaxPages));
        if (!GetErrors(nameof(PdfMaxPages)).Any())
        {
            Save(_settings with { PdfMaxPages = value });
        }
    }

    partial void OnPdfAllowColumnsChanged(bool value)
    {
        Save(_settings with { PdfAllowColumns = value });
    }

    partial void OnSearchMatchCaseChanged(bool value)
    {
        Save(_settings with { SearchMatchCase = value });
    }

    partial void OnSearchIncludeFoldersChanged(bool value)
    {
        Save(_settings with { SearchIncludeFolders = value });
    }

    partial void OnSearchShowAbsolutePathsChanged(bool value)
    {
        Save(_settings with { SearchShowAbsolutePaths = value });
    }

    partial void OnCheckSecretsBeforeExportChanged(bool value)
    {
        Save(_settings with { CheckSecretsBeforeExport = value });
    }

    private void Save(AppSettings settings)
    {
        // The new value applies to this run even when it cannot be stored.
        _settings = settings;
        try
        {
            _store.SaveSettings(settings);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _session.StatusText = UiText.SettingsCouldNotSaved(exception.Message);
            _logger.LogWarning(exception, "The application settings could not be saved.");
        }
    }
}
