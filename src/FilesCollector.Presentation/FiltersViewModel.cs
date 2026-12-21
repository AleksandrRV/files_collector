using System.ComponentModel.DataAnnotations;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FilesCollector.Infrastructure.Reporting;
using FilesCollector.Presentation.Services;
using FilesCollector.Presentation.Session;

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
    private Timer? _patternEditTimer;
    private bool _isLoading;
    private bool _isChangingGitIgnore;

    public FiltersViewModel(SessionState session, GitIgnoreService gitIgnore, UiServices ui)
    {
        _session = session;
        _ui = ui;
        GitIgnore = gitIgnore;
    }

    /// <summary>The .gitignore rules in use: status, files read, loading.</summary>
    public GitIgnoreService GitIgnore { get; }

    /// <summary>Raised after the scan options of the working preset changed; the plan must be recalculated.</summary>
    public event EventHandler? Changed;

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
    [NotifyPropertyChangedFor(nameof(ExcludePatternsState))]
    private string excludePatternsText = string.Empty;

    /// <summary>Whether the exclude patterns are the recommended ones, shown next to "Reset to recommended".</summary>
    public string ExcludePatternsState => RecommendedExclusions.AreRecommended(ParsePatterns(ExcludePatternsText))
        ? "The recommended exclusions: build output, dependencies, caches, IDE folders and files that usually hold secrets."
        : "Changed from the recommended exclusions.";

    /// <summary>
    /// Replaces the exclude patterns with the recommended ones (<see cref="RecommendedExclusions"/>).
    /// Patterns of the user's own that would be lost are named in a question first.
    /// </summary>
    [RelayCommand]
    private void ResetExcludePatternsToRecommended()
    {
        var custom = RecommendedExclusions.GetCustomPatterns(ParsePatterns(ExcludePatternsText));
        if (custom.Count > 0)
        {
            var shown = string.Join(Environment.NewLine, custom.Take(10)) + (custom.Count > 10 ? $"{Environment.NewLine}... and {custom.Count - 10} more" : string.Empty);
            if (!_ui.Dialogs.Confirm(
                "Reset exclude patterns",
                $"These patterns are not among the recommended ones and will be removed:{Environment.NewLine}{Environment.NewLine}{shown}{Environment.NewLine}{Environment.NewLine}Reset to the recommended patterns?",
                DialogSeverity.Warning))
            {
                return;
            }
        }

        ExcludePatternsText = string.Join(Environment.NewLine, RecommendedExclusions.Patterns);
        // A button, not typing: the patterns apply at once instead of after the typing pause.
        _patternEditTimer?.Dispose();
        _patternEditTimer = null;
        ApplyChanges();
        _session.StatusText = "Exclude patterns reset to the recommended ones.";
    }

    [ObservableProperty]
    [Range(1, MaxFileSizeKiBLimit, ErrorMessage = "Enter a whole number from 1 to 2097151 (KiB).")]
    private int maxFileSizeKiB = 5120;

    [ObservableProperty]
    private CollectionMode binaryFileMode = CollectionMode.Listed;

    [ObservableProperty]
    private bool redactRootPath;

    [ObservableProperty]
    private bool includeFileMetadataBlocks = true;

    /// <summary>Whether the signatures (Signatures mode) show private members too.</summary>
    [ObservableProperty]
    private bool signaturesIncludePrivateMembers;

    [ObservableProperty]
    [Range(0, InventoryRefreshMinutesLimit, ErrorMessage = "Enter a whole number from 0 to 1440 (minutes).")]
    private int inventoryRefreshMinutes;

    /// <summary>Code page for text files that are not UTF-8 or UTF-16 (0 = the Windows ANSI code page).</summary>
    [ObservableProperty]
    private int legacyTextCodePage;

    /// <summary>Which ignore files the preset applies (automatic by default).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GitIgnoreModeText))]
    [NotifyCanExecuteChangedFor(nameof(RemoveGitIgnoreCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestoreAutoGitIgnoreCommand))]
    private GitIgnoreMode gitIgnoreMode = GitIgnoreMode.Auto;

    /// <summary>The chosen file in <see cref="GitIgnoreMode.Custom"/>, relative to the scan root (absolute on another drive).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GitIgnoreModeText))]
    private string gitIgnorePath = string.Empty;

    /// <summary>The setting in words: "Automatic", "File: tools/.gitignore", "Off".</summary>
    public string GitIgnoreModeText => GitIgnoreMode switch
    {
        GitIgnoreMode.Custom => $"File: {GitIgnorePath}",
        GitIgnoreMode.Off => "Off (removed in this preset)",
        _ => "Automatic: the scan root, its folders and its Git repository"
    };

    /// <summary>
    /// Shows the scan options of a newly activated preset without reporting them as changes.
    /// The caller reloads the .gitignore rules afterwards (<see cref="GitIgnoreService.Reload"/>).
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
            SignaturesIncludePrivateMembers = options.SignaturesIncludePrivateMembers;
            InventoryRefreshMinutes = options.InventoryRefreshMinutes;
            GitIgnoreMode = options.GitIgnoreMode;
            GitIgnorePath = options.GitIgnoreMode == GitIgnoreMode.Custom ? options.GitIgnorePath ?? string.Empty : string.Empty;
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

    public void Dispose()
    {
        _patternEditTimer?.Dispose();
    }

    /// <summary>"Remove": no ignore file is applied; remembered in the preset.</summary>
    [RelayCommand(CanExecute = nameof(CanRemoveGitIgnore))]
    private void RemoveGitIgnore()
    {
        SetGitIgnore(GitIgnoreMode.Off, string.Empty, "The .gitignore rules are removed from this preset.");
    }

    private bool CanRemoveGitIgnore() => GitIgnoreMode != GitIgnoreMode.Off;

    /// <summary>"Restore auto": the .gitignore files are found automatically again.</summary>
    [RelayCommand(CanExecute = nameof(CanRestoreAutoGitIgnore))]
    private void RestoreAutoGitIgnore()
    {
        SetGitIgnore(GitIgnoreMode.Auto, string.Empty, "The .gitignore files are found automatically again.");
    }

    private bool CanRestoreAutoGitIgnore() => GitIgnoreMode != GitIgnoreMode.Auto;

    /// <summary>"Choose another...": one file applies instead of the automatic search, stored relative to the scan root.</summary>
    [RelayCommand]
    private void ChooseGitIgnore()
    {
        var current = new ScanOptions { GitIgnoreMode = GitIgnoreMode, GitIgnorePath = GitIgnorePath }.ResolveCustomGitIgnorePath(_session.ScanRoot);
        var initialDirectory = current is not null && File.Exists(current) ? Path.GetDirectoryName(current) : _session.ScanRoot;
        var filePath = _ui.FilePicker.PickFileToOpen(
            "Choose a .gitignore file",
            GitIgnoreFileFilters,
            Directory.Exists(initialDirectory) ? initialDirectory : null,
            ".gitignore");
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        var storedPath = ScanOptions.ToStoredGitIgnorePath(filePath, _session.ScanRoot);
        if (GitIgnoreMode == GitIgnoreMode.Custom && string.Equals(GitIgnorePath, storedPath, StringComparison.OrdinalIgnoreCase))
        {
            // The same file again: read it again (edits are normally picked up by themselves).
            GitIgnore.Reload();
            _session.StatusText = $".gitignore rules reloaded: {storedPath}";
            return;
        }

        SetGitIgnore(GitIgnoreMode.Custom, storedPath, $".gitignore file chosen: {storedPath}");
    }

    /// <summary>Changes the mode and the path together: one change of the preset, one load of the rules.</summary>
    private void SetGitIgnore(GitIgnoreMode mode, string path, string status)
    {
        _isChangingGitIgnore = true;
        try
        {
            GitIgnorePath = path;
            GitIgnoreMode = mode;
        }
        finally
        {
            _isChangingGitIgnore = false;
        }

        OnGitIgnoreSettingChanged();
        _session.StatusText = status;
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

    partial void OnSignaturesIncludePrivateMembersChanged(bool value) => ApplyChanges();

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
        // The inventory walks links (or skips them) again; the tree follows the new inventory.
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

    partial void OnGitIgnoreModeChanged(GitIgnoreMode value) => OnGitIgnoreSettingChanged();

    partial void OnGitIgnorePathChanged(string value) => OnGitIgnoreSettingChanged();

    private void OnGitIgnoreSettingChanged()
    {
        if (_isLoading || _isChangingGitIgnore)
        {
            // A preset is being loaded (the caller reloads the rules), or both values are being set.
            return;
        }

        ApplyChanges();
        GitIgnore.Reload();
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
        options.SignaturesIncludePrivateMembers = SignaturesIncludePrivateMembers;
        if (!GetErrors(nameof(InventoryRefreshMinutes)).Any())
        {
            options.InventoryRefreshMinutes = InventoryRefreshMinutes;
        }

        options.GitIgnoreMode = GitIgnoreMode;
        options.GitIgnorePath = GitIgnoreMode == GitIgnoreMode.Custom ? GitIgnorePath.Trim() : string.Empty;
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
