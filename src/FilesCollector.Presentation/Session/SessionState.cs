using CommunityToolkit.Mvvm.ComponentModel;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FilesCollector.Presentation.Localization;

namespace FilesCollector.Presentation.Session;

/// <summary>
/// The working state shared by the view models of the main window: the scan root, the
/// working copy of the active preset, its path rules and the filters derived from it.
/// </summary>
/// <remarks>
/// One instance per window, changed on the UI thread only. Each piece has one owner that
/// writes it: <see cref="ActivePreset"/> and <see cref="Rules"/> (loading) belong to
/// <see cref="PresetsViewModel"/>; <see cref="ScanRoot"/> and
/// <see cref="ExcludedDirectories"/> to <see cref="MainWindowViewModel"/>;
/// <see cref="GitIgnoreFilter"/> to <see cref="GitIgnoreService"/>. The others read them.
/// </remarks>
public sealed partial class SessionState : ObservableObject
{
    private Preset? _activePreset;

    /// <summary>Full path of the scan root without a trailing separator; empty before the first root.</summary>
    [ObservableProperty]
    private string scanRoot = string.Empty;

    /// <summary>The message in the status bar.</summary>
    [ObservableProperty]
    private string statusText = UiText.Ready;

    /// <summary>
    /// The working copy of the active preset. Filters, formats and the default mode are
    /// edited here directly; saving writes a copy to the repository.
    /// </summary>
    /// <exception cref="InvalidOperationException">No preset has been activated yet.</exception>
    public Preset ActivePreset
    {
        get => _activePreset ?? throw new InvalidOperationException("No preset is active yet.");
        set => _activePreset = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>False only while the window is being created, before the first preset is activated.</summary>
    public bool HasActivePreset => _activePreset is not null;

    /// <summary>Path rules of the active preset, including unsaved changes.</summary>
    public RuleSet Rules { get; } = new();

    /// <summary>Program folders inside the scan root, left out of the tree, the inventory and the report.</summary>
    public IReadOnlyList<string> ExcludedDirectories { get; set; } = [];

    /// <summary>Rules of the selected .gitignore file for the current scan root; <see langword="null"/> when none apply.</summary>
    public GitIgnoreFilter? GitIgnoreFilter { get; set; }

    /// <summary>Whether links are followed, as the active preset says (false before a preset is active).</summary>
    public bool FollowReparsePoints => _activePreset?.ScanOptions.FollowReparsePoints ?? false;

    /// <summary>Mode of files without a rule (the preset's default mode).</summary>
    public CollectionMode DefaultMode => _activePreset?.GlobalMode ?? CollectionMode.Full;

    public bool HasScanRoot => !string.IsNullOrWhiteSpace(ScanRoot);

    /// <summary>True when <paramref name="path"/> is the current scan root.</summary>
    public bool IsCurrentRoot(string path)
    {
        return HasScanRoot && FilePaths.AreSame(path, ScanRoot);
    }

    /// <summary>
    /// A new preset with the settings of the working copy, its current path rules and the
    /// scan root; nothing is shared with the working copy.
    /// </summary>
    public Preset CreatePresetFromWorkingState(Guid id, string name, DateTimeOffset createdAt, DateTimeOffset updatedAt, Guid? prefixPresetId)
    {
        var active = ActivePreset;
        return new Preset
        {
            Id = id,
            Name = name,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            GlobalMode = active.GlobalMode,
            ExtensionRules = active.ExtensionRules.ToList(),
            PathRules = Rules.Rules.ToList(),
            ScanOptions = active.ScanOptions.Clone(),
            ScanRootPath = active.RememberScanRoot ? ScanRoot : string.Empty,
            RememberScanRoot = active.RememberScanRoot,
            PrefixPresetId = prefixPresetId
        };
    }

    /// <summary>The path of <paramref name="fullPath"/> relative to the scan root, with forward slashes.</summary>
    public string GetRelativePath(string fullPath)
    {
        return RuleSet.NormalizeRelativePath(Path.GetRelativePath(ScanRoot, fullPath));
    }
}
