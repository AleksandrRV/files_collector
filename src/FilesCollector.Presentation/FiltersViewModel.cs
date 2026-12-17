using System.ComponentModel.DataAnnotations;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FilesCollector.Infrastructure.Reporting;
using FilesCollector.Presentation.Services;
using FilesCollector.Presentation.Session;
using Microsoft.Extensions.Logging;

namespace FilesCollector.Presentation;

/// <summary>
/// The "Filters" tab: scan options of the active preset (hidden and system files, links,
/// size limit, patterns, .gitignore, encoding, output options). Edits go to the working
/// copy of the active preset.
/// </summary>
/// <remarks>
/// The numeric fields are checked against the ranges a preset file accepts. A value out of
/// range is shown as an error (<see cref="System.ComponentModel.INotifyDataErrorInfo"/>) and
/// not applied: the preset keeps its last valid value.
/// </remarks>
public sealed partial class FiltersViewModel : ObservableValidator, IDisposable
{
    public const int MaxFileSizeKiBLimit = (int)PresetImportValidator.MaxFileSizeKiB;
    public const int InventoryRefreshMinutesLimit = PresetImportValidator.MaxInventoryRefreshMinutes;

    private static readonly TimeSpan PatternEditDelay = TimeSpan.FromMilliseconds(600);

    private static readonly FileTypeFilter[] GitIgnoreFileFilters =
    [
        new("Git ignore files (.gitignore)", [".gitignore", "*.gitignore"]),
        FileTypeFilter.AllFiles
    ];

    private readonly SessionState _session;
    private readonly UiServices _ui;
    private readonly ILogger<FiltersViewModel> _logger;
    private Timer? _patternEditTimer;
    private bool _isLoading;

    public FiltersViewModel(SessionState session, UiServices ui, ILogger<FiltersViewModel> logger)
    {
        _session = session;
        _ui = ui;
        _logger = logger;
    }

    /// <summary>Raised after the scan options of the working preset changed; the plan must be recalculated.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised when the visible tree is no longer right: other .gitignore rules or a different link setting.</summary>
    public event EventHandler? TreeRebuildRequired;

    /// <summary>Raised when "Follow reparse points" changed (the inventory may have to walk links now).</summary>
    public event EventHandler<bool>? FollowReparsePointsChanged;

    /// <summary>Raised when the period of the background inventory refresh changed, also while a preset loads.</summary>
    public event EventHandler<int>? InventoryRefreshMinutesChanged;

    /// <summary>Choices for <see cref="LegacyTextCodePage"/>; the first one names the code page of this system.</summary>
    public IReadOnlyList<LegacyTextEncodingOption> LegacyTextEncodingOptions { get; } = CreateLegacyTextEncodingOptions();

    [ObservableProperty]
    private bool includeHidden;

    [ObservableProperty]
    private bool includeSystem;

    [ObservableProperty]
    private bool followReparsePoints;

    [ObservableProperty]
    private string includePatternsText = string.Empty;

    [ObservableProperty]
    private string excludePatternsText = string.Empty;

    [ObservableProperty]
    [Range(1, MaxFileSizeKiBLimit, ErrorMessage = "Enter a whole number from 1 to 2097151 (KiB).")]
    private int maxFileSizeKiB = 5120;

    [ObservableProperty]
    private CollectionMode binaryFileMode = CollectionMode.Listed;

    [ObservableProperty]
    private bool redactRootPath;

    [ObservableProperty]
    private bool includeFileMetadataBlocks = true;

    [ObservableProperty]
    [Range(0, InventoryRefreshMinutesLimit, ErrorMessage = "Enter a whole number from 0 to 1440 (minutes).")]
    private int inventoryRefreshMinutes;

    /// <summary>Code page for text files that are not UTF-8 or UTF-16 (0 = the Windows ANSI code page).</summary>
    [ObservableProperty]
    private int legacyTextCodePage;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearGitIgnoreCommand))]
    private string gitIgnorePath = string.Empty;

    [ObservableProperty]
    private string gitIgnoreStatus = "No .gitignore file is selected.";

    /// <summary>
    /// Shows the scan options of a newly activated preset without reporting them as changes.
    /// The caller reloads the .gitignore rules afterwards (<see cref="ReloadGitIgnoreFilter"/>).
    /// </summary>
    public void Load(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var options = preset.ScanOptions;
        _isLoading = true;
        try
        {
            IncludeHidden = options.IncludeHidden;
            IncludeSystem = options.IncludeSystem;
            FollowReparsePoints = options.FollowReparsePoints;
            MaxFileSizeKiB = Math.Max(1, (int)Math.Min(int.MaxValue, options.MaxFileSizeBytes / 1024));
            BinaryFileMode = options.BinaryFileMode;
            RedactRootPath = options.RedactRootPath;
            IncludeFileMetadataBlocks = options.IncludeFileMetadataBlocks;
            InventoryRefreshMinutes = options.InventoryRefreshMinutes;
            GitIgnorePath = options.GitIgnorePath ?? string.Empty;
            LegacyTextCodePage = LegacyTextEncodings.IsSupported(options.LegacyTextCodePage)
                ? options.LegacyTextCodePage
                : LegacyTextEncodings.SystemDefault;
            IncludePatternsText = string.Join(Environment.NewLine, options.IncludePatterns);
            ExcludePatternsText = string.Join(Environment.NewLine, options.ExcludePatterns);
            // A stored value is valid (or was clamped on import); an error left from editing
            // the previous preset goes away.
            ClearErrors();
        }
        finally
        {
            _isLoading = false;
        }
    }

    /// <summary>
    /// Reads the rules of the selected .gitignore file into <see cref="SessionState.GitIgnoreFilter"/>.
    /// The filter is built for the current scan root, because .gitignore patterns are
    /// relative to the folder that contains the file.
    /// </summary>
    public void ReloadGitIgnoreFilter()
    {
        _session.GitIgnoreFilter = null;
        var configuredPath = GitIgnorePath.Trim();
        if (string.IsNullOrEmpty(configuredPath))
        {
            GitIgnoreStatus = "No .gitignore file is selected.";
            return;
        }

        if (!_session.HasScanRoot)
        {
            GitIgnoreStatus = "The .gitignore file will be applied once a scan root is loaded.";
            return;
        }

        try
        {
            var fullPath = Path.GetFullPath(configuredPath);
            if (!File.Exists(fullPath))
            {
                GitIgnoreStatus = $"The .gitignore file was not found: {fullPath}";
                _logger.LogWarning("The selected .gitignore file {GitIgnorePath} does not exist.", fullPath);
                return;
            }

            var filter = GitIgnoreFilter.Load(fullPath, _session.ScanRoot);
            if (filter.IsEmpty)
            {
                GitIgnoreStatus = $"The .gitignore file contains no rules: {fullPath}";
                return;
            }

            _session.GitIgnoreFilter = filter;
            GitIgnoreStatus = $"{filter.PatternCount} rule(s) applied from {fullPath}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            GitIgnoreStatus = $"The .gitignore file could not be read: {exception.Message}";
            _logger.LogWarning(exception, "The selected .gitignore file {GitIgnorePath} could not be read.", configuredPath);
        }
    }

    public void Dispose()
    {
        _patternEditTimer?.Dispose();
    }

    [RelayCommand]
    private void SelectGitIgnore()
    {
        var initialDirectory = !string.IsNullOrWhiteSpace(GitIgnorePath) && File.Exists(GitIgnorePath)
            ? Path.GetDirectoryName(Path.GetFullPath(GitIgnorePath))
            : _session.ScanRoot;
        var filePath = _ui.FilePicker.PickFileToOpen(
            "Select a .gitignore file",
            GitIgnoreFileFilters,
            Directory.Exists(initialDirectory) ? initialDirectory : null,
            ".gitignore");
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        var selectedPath = Path.GetFullPath(filePath);
        if (string.Equals(GitIgnorePath, selectedPath, StringComparison.OrdinalIgnoreCase))
        {
            // The same file was chosen again: reload it so that edits made outside the
            // application are picked up.
            ReloadGitIgnoreFilter();
            TreeRebuildRequired?.Invoke(this, EventArgs.Empty);
            Changed?.Invoke(this, EventArgs.Empty);
            _session.StatusText = $".gitignore rules reloaded: {selectedPath}";
            return;
        }

        GitIgnorePath = selectedPath;
    }

    [RelayCommand(CanExecute = nameof(CanClearGitIgnore))]
    private void ClearGitIgnore()
    {
        GitIgnorePath = string.Empty;
    }

    private bool CanClearGitIgnore()
    {
        return !string.IsNullOrWhiteSpace(GitIgnorePath);
    }

    partial void OnIncludeHiddenChanged(bool value) => ApplyChanges();

    partial void OnIncludeSystemChanged(bool value) => ApplyChanges();

    partial void OnMaxFileSizeKiBChanged(int value)
    {
        if (IsValid(value, nameof(MaxFileSizeKiB)))
        {
            ApplyChanges();
        }
    }

    partial void OnBinaryFileModeChanged(CollectionMode value) => ApplyChanges();

    partial void OnRedactRootPathChanged(bool value) => ApplyChanges();

    partial void OnIncludeFileMetadataBlocksChanged(bool value) => ApplyChanges();

    partial void OnLegacyTextCodePageChanged(int value) => ApplyChanges();

    partial void OnIncludePatternsTextChanged(string value) => ScheduleChanges();

    partial void OnExcludePatternsTextChanged(string value) => ScheduleChanges();

    partial void OnFollowReparsePointsChanged(bool value)
    {
        if (_isLoading || !_session.HasActivePreset)
        {
            return;
        }

        ApplyChanges();
        // The option changes both the tree (links become expandable) and the inventory
        // (links are walked).
        TreeRebuildRequired?.Invoke(this, EventArgs.Empty);
        FollowReparsePointsChanged?.Invoke(this, value);
    }

    partial void OnInventoryRefreshMinutesChanged(int value)
    {
        // While a preset loads the stored value is passed on as it is, as before.
        if (_isLoading || IsValid(value, nameof(InventoryRefreshMinutes)))
        {
            ApplyChanges();
            InventoryRefreshMinutesChanged?.Invoke(this, value);
        }
    }

    /// <summary>Checks the range of a numeric field; an error is shown next to the field.</summary>
    private bool IsValid(int value, string propertyName)
    {
        ValidateProperty(value, propertyName);
        return !GetErrors(propertyName).Any();
    }

    partial void OnGitIgnorePathChanged(string value)
    {
        if (_isLoading)
        {
            // A preset is being loaded; the caller reloads the filter afterwards.
            return;
        }

        ReloadGitIgnoreFilter();
        ApplyChanges();
        TreeRebuildRequired?.Invoke(this, EventArgs.Empty);
        _session.StatusText = string.IsNullOrWhiteSpace(value)
            ? "The .gitignore filter has been reset."
            : $".gitignore filter applied: {value}";
    }

    /// <summary>Patterns are typed character by character: they are applied once typing pauses.</summary>
    private void ScheduleChanges()
    {
        _patternEditTimer?.Dispose();
        _patternEditTimer = new Timer(_ =>
        {
            _ui.Dispatcher.Post(ApplyChanges);
        }, null, PatternEditDelay, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Writes every option of the tab into the working preset and reports the change.</summary>
    private void ApplyChanges()
    {
        if (_isLoading || !_session.HasActivePreset)
        {
            return;
        }

        var options = _session.ActivePreset.ScanOptions;
        options.IncludeHidden = IncludeHidden;
        options.IncludeSystem = IncludeSystem;
        options.FollowReparsePoints = FollowReparsePoints;
        if (!GetErrors(nameof(MaxFileSizeKiB)).Any())
        {
            options.MaxFileSizeBytes = MaxFileSizeKiB * 1024L;
        }

        options.BinaryFileMode = BinaryFileMode;
        options.RedactRootPath = RedactRootPath;
        options.IncludeFileMetadataBlocks = IncludeFileMetadataBlocks;
        if (!GetErrors(nameof(InventoryRefreshMinutes)).Any())
        {
            options.InventoryRefreshMinutes = InventoryRefreshMinutes;
        }

        options.GitIgnorePath = GitIgnorePath.Trim();
        options.LegacyTextCodePage = LegacyTextEncodings.IsSupported(LegacyTextCodePage) ? LegacyTextCodePage : LegacyTextEncodings.SystemDefault;
        options.IncludePatterns = ParsePatterns(IncludePatternsText);
        options.ExcludePatterns = ParsePatterns(ExcludePatternsText);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static List<string> ParsePatterns(string value)
    {
        return value
            .Split(['\r', '\n', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static LegacyTextEncodingOption[] CreateLegacyTextEncodingOptions()
    {
        var systemCodePage = LegacyTextEncodingResolver.SystemCodePage;
        var systemName = LegacyTextEncodings.Options.FirstOrDefault(option => option.CodePage == systemCodePage)?.DisplayName
            ?? $"code page {systemCodePage}";
        return LegacyTextEncodings.Options
            .Select(option => option.CodePage == LegacyTextEncodings.SystemDefault
                ? option with { DisplayName = $"System default: {systemName}" }
                : option)
            .ToArray();
    }
}
