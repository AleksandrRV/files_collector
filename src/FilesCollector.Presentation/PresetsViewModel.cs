using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Settings;
using FilesCollector.Presentation.Localization;
using FilesCollector.Presentation.Services;
using FilesCollector.Presentation.Session;
using Microsoft.Extensions.Logging;

namespace FilesCollector.Presentation;

/// <summary>
/// The presets: the list, the active preset and its unsaved changes, and the commands of
/// the "Preset" tab (new, save, rename, delete, discard, import, export).
/// </summary>
/// <remarks>
/// The working copy of the active preset lives in <see cref="SessionState.ActivePreset"/>;
/// the other tabs edit it. Activating a preset raises <see cref="ActivePresetChanged"/>,
/// whose handler shows the preset in those tabs.
/// </remarks>
public sealed partial class PresetsViewModel : ObservableObject
{
    private readonly IPresetRepository _repository;
    private readonly IAppSessionStore _appSessionStore;
    private readonly SessionState _session;
    private readonly PrefixPresetsViewModel _prefixPresets;
    private readonly UiServices _ui;
    private readonly ILogger<PresetsViewModel> _logger;
    private PresetWorkingState? _savedState;
    private bool _suppressSelection;
    private bool _suppressPrefixState;

    public PresetsViewModel(
        IPresetRepository repository,
        IAppSessionStore appSessionStore,
        SessionState session,
        PrefixPresetsViewModel prefixPresets,
        UiServices ui,
        ILogger<PresetsViewModel> logger)
    {
        _repository = repository;
        _appSessionStore = appSessionStore;
        _session = session;
        _prefixPresets = prefixPresets;
        _ui = ui;
        _logger = logger;
        _prefixPresets.StateChanged += OnPrefixPresetStateChanged;
    }

    /// <summary>
    /// Raised while a preset is activated, after its rules and prefix are in place and before
    /// it is marked as saved. The handler shows the preset's settings in the other tabs.
    /// </summary>
    public event EventHandler? ActivePresetChanged;

    /// <summary>Raised after the user switched to a preset whose scan root should be shown.</summary>
    public event EventHandler<string>? ScanRootRequested;

    public ObservableCollection<PresetListItem> Items { get; } = [];

    [ObservableProperty]
    private Guid selectedId;

    [ObservableProperty]
    private string activeName = string.Empty;

    [ObservableProperty]
    private bool isDirty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RenameCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    private bool isDefault;

    /// <summary>
    /// "Remember scan root in preset" (decision 8). On: selecting the preset opens its folder,
    /// and saving it stores the open folder. Off: the preset leaves the open folder as it is
    /// and stores none. A change of the option is a change of the preset (Save keeps it).
    /// </summary>
    public bool RememberScanRoot
    {
        get => !_session.HasActivePreset || _session.ActivePreset.RememberScanRoot;
        set
        {
            if (!_session.HasActivePreset || _session.ActivePreset.RememberScanRoot == value)
            {
                return;
            }

            _session.ActivePreset.RememberScanRoot = value;
            OnPropertyChanged();
            UpdateDirtyState();
            _session.StatusText = value
                ? UiText.PresetRemembersFolderOnceSaved(ActiveName)
                : UiText.PresetKeepsOpenFolderOnceSaved(ActiveName);
        }
    }

    /// <summary>Loads the list and activates the preset of the previous session (or the default preset).</summary>
    public void Initialize()
    {
        LoadList();
        var lastPreset = _appSessionStore.GetLastPresetId() is { } lastPresetId ? _repository.Get(lastPresetId) : null;
        Activate(lastPreset ?? GetDefaultPreset());
    }

    /// <summary>Compares the working state with the saved one.</summary>
    public void UpdateDirtyState()
    {
        if (_savedState is null || !_session.HasActivePreset)
        {
            return;
        }

        IsDirty = !CaptureState().IsEquivalentTo(_savedState);
    }

    /// <summary>Takes the current working state as the saved one.</summary>
    public void ResetDirtyState()
    {
        _savedState = CaptureState();
        IsDirty = false;
    }

    /// <summary>
    /// Asks what to do with unsaved changes before the active preset is left (another preset,
    /// import, exit). Returns <c>false</c> when the user cancelled or saving failed.
    /// </summary>
    public bool ConfirmLeavingActivePreset()
    {
        if (!IsDirty)
        {
            return true;
        }

        var decision = _ui.Dialogs.AskToSaveChanges(UiText.UnsavedChanges, UiText.SaveChangesPreset(ActiveName));
        if (decision == UnsavedChangesDecision.Save && !SaveCurrent())
        {
            return false;
        }

        return decision != UnsavedChangesDecision.Cancel;
    }

    [RelayCommand]
    private void New()
    {
        if (!ConfirmLeavingActivePreset())
        {
            return;
        }

        var name = RequestValidName(UiText.NewPreset, UiText.PresetName, string.Empty, null);
        if (name is null)
        {
            return;
        }

        var now = DateTimeOffset.Now;
        var preset = new Preset
        {
            Id = Guid.NewGuid(),
            Name = name,
            CreatedAt = now,
            UpdatedAt = now,
            GlobalMode = CollectionMode.Full,
            ExtensionRules = [],
            PathRules = [],
            ScanOptions = PresetDefaults.CreateScanOptions(),
            ScanRootPath = _session.ScanRoot,
            PrefixPresetId = _prefixPresets.SelectedId
        };
        _repository.Save(preset);
        LoadList();
        Activate(_repository.Get(preset.Id) ?? preset);
        _session.StatusText = UiText.PresetCreated(preset.Name);
    }

    [RelayCommand]
    private void Save()
    {
        SaveCurrent();
    }

    [RelayCommand]
    private void SaveAs()
    {
        var name = RequestValidName(UiText.SavePreset, UiText.NewPresetName, ActiveName, null);
        if (name is null)
        {
            return;
        }

        var now = DateTimeOffset.Now;
        var preset = CreateCurrentPreset(Guid.NewGuid(), name, now, now);
        _repository.Save(preset);
        LoadList();
        Activate(_repository.Get(preset.Id) ?? preset);
        _session.StatusText = UiText.PresetSavedAs(preset.Name);
    }

    /// <summary>
    /// Renames the stored preset only. Unsaved changes of the working copy stay unsaved (the
    /// name is not part of the dirty state), so a rename never saves them implicitly.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRenameOrDelete))]
    private void Rename()
    {
        var active = _session.ActivePreset;
        var newName = RequestValidName(UiText.RenamePreset, UiText.PresetName, ActiveName, active.Id);
        if (newName is null)
        {
            return;
        }

        try
        {
            var stored = _repository.Get(active.Id);
            if (stored is null)
            {
                _session.StatusText = UiText.PresetNoLongerAvailableCannotRenamed;
                return;
            }

            stored.Name = newName;
            _repository.Save(stored);
            active.Name = newName;
            ActiveName = newName;
            WithoutSelectionHandling(() =>
            {
                LoadList();
                SelectedId = active.Id;
            });
            OnPropertyChanged(nameof(SelectedId));
            _session.StatusText = IsDirty
                ? UiText.PresetRenamedOtherChangesStillUnsaved(newName)
                : UiText.PresetRenamed(newName);
        }
        catch (ArgumentException exception)
        {
            _session.StatusText = exception.Message;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _session.StatusText = UiText.PresetRenameFailed(exception.Message);
            _logger.LogWarning(exception, "Preset rename failed.");
        }
    }

    [RelayCommand(CanExecute = nameof(CanRenameOrDelete))]
    private void Delete()
    {
        if (!_ui.Dialogs.Confirm(UiText.DeletePreset, UiText.DeletePresetCannotUndone(ActiveName), DialogSeverity.Warning))
        {
            return;
        }

        if (!ConfirmPrefixSwitch(_repository.Get(PresetDefaults.DefaultPresetId)?.PrefixPresetId))
        {
            return;
        }

        if (_repository.Delete(_session.ActivePreset.Id))
        {
            LoadList();
            Activate(GetDefaultPreset());
            _session.StatusText = UiText.PresetDeleted;
        }
    }

    private bool CanRenameOrDelete()
    {
        return !IsDefault;
    }

    [RelayCommand]
    private void Discard()
    {
        var saved = _repository.Get(_session.ActivePreset.Id) ?? GetDefaultPreset();
        if (!ConfirmPrefixSwitch(saved.PrefixPresetId))
        {
            return;
        }

        Activate(saved);
        _session.StatusText = UiText.UnsavedPresetChangesDiscarded;
    }

    [RelayCommand]
    private void Export()
    {
        var suggestedFileName = $"{FileNames.Sanitize(ActiveName, "preset")}.preset.json";
        var filePath = _ui.FilePicker.PickFileToSave(UiText.ExportPreset, PresetFileTransfer.FileFilters, suggestedFileName);
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        try
        {
            // The export describes what the user sees, including unsaved changes: path rules
            // live in the rule set and the prefix in its own view model, so the preset is
            // assembled from the current state.
            var active = _session.ActivePreset;
            PresetFileTransfer.Export(CreateCurrentPreset(active.Id, ActiveName, active.CreatedAt, active.UpdatedAt), filePath);
            _session.StatusText = UiText.PresetExported(filePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _session.StatusText = UiText.PresetExportFailed(exception.Message);
            _logger.LogWarning(exception, "Preset export failed for {FilePath}.", filePath);
        }
    }

    [RelayCommand]
    private void Import()
    {
        var filePath = _ui.FilePicker.PickFileToOpen(UiText.ImportPreset, PresetFileTransfer.FileFilters);
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        if (!PresetFileTransfer.TryRead(filePath, out var data, out var error, out var readException))
        {
            if (readException is not null)
            {
                _logger.LogWarning(readException, "Preset import failed for {FilePath}.", filePath);
            }

            ReportImportFailure(filePath, error);
            return;
        }

        if (!ConfirmLeavingActivePreset() || !ConfirmPrefixSwitch(null))
        {
            return;
        }

        try
        {
            var preset = data.ToPreset(PresetFileTransfer.CreateUniqueName(data.Name, Items), _session.ScanRoot);
            _repository.Save(preset);
            LoadList();
            Activate(_repository.Get(preset.Id) ?? preset);
            ResetDirtyState();
            _session.StatusText = UiText.PresetImported(preset.Name);
        }
        catch (ArgumentException exception)
        {
            ReportImportFailure(filePath, exception.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "The imported preset could not be saved.");
            ReportImportFailure(filePath, UiText.ImportedPresetCouldNotSaved(exception.Message));
        }
    }

    partial void OnSelectedIdChanged(Guid value)
    {
        if (!_suppressSelection && value != Guid.Empty && value != _session.ActivePreset.Id)
        {
            TrySwitchTo(value);
        }
    }

    private void TrySwitchTo(Guid id)
    {
        if (!ConfirmLeavingActivePreset())
        {
            RestoreSelection();
            return;
        }

        var preset = _repository.Get(id);
        if (preset is null)
        {
            _session.StatusText = UiText.SelectedPresetNoLongerAvailable;
            RestoreSelection();
            return;
        }

        if (!ConfirmPrefixSwitch(preset.PrefixPresetId))
        {
            RestoreSelection();
            return;
        }

        Activate(preset);
        // A preset that does not remember its folder leaves the open folder as it is.
        var presetRoot = preset.RememberScanRoot && !string.IsNullOrWhiteSpace(preset.ScanRootPath) && Directory.Exists(preset.ScanRootPath)
            ? preset.ScanRootPath
            : _session.ScanRoot;
        ScanRootRequested?.Invoke(this, presetRoot);
        ResetDirtyState();
        _session.StatusText = UiText.PresetSelected(preset.Name);
    }

    /// <summary>
    /// Makes <paramref name="preset"/> the working preset. Callers confirm leaving the
    /// previous preset and switching the prefix beforehand.
    /// </summary>
    private void Activate(Preset preset)
    {
        _session.ActivePreset = preset;
        _session.Rules.LoadRules(preset.PathRules);
        _suppressPrefixState = true;
        try
        {
            if (!_prefixPresets.Select(preset.PrefixPresetId))
            {
                // Only happens when saving the previous prefix failed; the preset then keeps
                // its prefix id and shows as changed.
                _logger.LogWarning("The prefix preset of preset {PresetName} could not be selected.", preset.Name);
            }
        }
        finally
        {
            _suppressPrefixState = false;
        }

        ActivePresetChanged?.Invoke(this, EventArgs.Empty);
        OnPropertyChanged(nameof(RememberScanRoot));
        _savedState = CaptureState();
        ActiveName = preset.Name;
        IsDefault = preset.Id == PresetDefaults.DefaultPresetId;
        IsDirty = false;
        WithoutSelectionHandling(() =>
        {
            SelectedId = preset.Id;
            OnPropertyChanged(nameof(SelectedId));
        });
        _appSessionStore.SetLastPresetId(preset.Id);
    }

    /// <summary>
    /// Activating a preset selects its prefix preset. When that changes the prefix and the
    /// current prefix has unsaved changes, the user decides first.
    /// </summary>
    private bool ConfirmPrefixSwitch(Guid? targetPrefixPresetId)
    {
        return _prefixPresets.SelectedId == targetPrefixPresetId || _prefixPresets.ConfirmLeavingCurrent();
    }

    private bool SaveCurrent()
    {
        try
        {
            var active = _session.ActivePreset;
            var preset = CreateCurrentPreset(active.Id, active.Name, active.CreatedAt, active.UpdatedAt);
            _repository.Save(preset);
            WithoutSelectionHandling(() =>
            {
                LoadList();
                Activate(_repository.Get(preset.Id) ?? preset);
            });
            OnPropertyChanged(nameof(SelectedId));
            _session.StatusText = UiText.PresetSaved(preset.Name);
            return true;
        }
        catch (ArgumentException exception)
        {
            _session.StatusText = exception.Message;
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _session.StatusText = UiText.PresetSaveFailed(exception.Message);
            return false;
        }
    }

    private void OnPrefixPresetStateChanged(object? sender, EventArgs e)
    {
        if (!_suppressPrefixState)
        {
            UpdateDirtyState();
        }
    }

    private Preset CreateCurrentPreset(Guid id, string name, DateTimeOffset createdAt, DateTimeOffset updatedAt)
    {
        return _session.CreatePresetFromWorkingState(id, name, createdAt, updatedAt, _prefixPresets.SelectedId);
    }

    private PresetWorkingState CaptureState()
    {
        return PresetWorkingState.Capture(_session.ActivePreset, _session.Rules, _session.ScanRoot, _prefixPresets.SelectedId);
    }

    private void LoadList()
    {
        Items.Clear();
        foreach (var preset in _repository.GetAll())
        {
            Items.Add(new PresetListItem(preset.Id, preset.Name, preset.Id == PresetDefaults.DefaultPresetId));
        }
    }

    private Preset GetDefaultPreset()
    {
        return _repository.Get(PresetDefaults.DefaultPresetId)
            ?? throw new InvalidOperationException("The default preset could not be loaded.");
    }

    /// <summary>
    /// Asks for a name; the dialog shows why a name cannot be used as it is typed. Returns the
    /// name trimmed, or <see langword="null"/> when cancelled (or, with a dialog that does not
    /// check, invalid: the reason goes to the status bar).
    /// </summary>
    private string? RequestValidName(string title, string prompt, string initialName, Guid? currentId)
    {
        var name = _ui.Dialogs.PromptForText(title, prompt, initialName, text => PresetNameValidator.Validate(text, Items, currentId));
        if (name is null)
        {
            return null;
        }

        var validationError = PresetNameValidator.Validate(name, Items, currentId);
        if (validationError is not null)
        {
            _session.StatusText = validationError;
            return null;
        }

        return name.Trim();
    }

    private void ReportImportFailure(string filePath, string details)
    {
        _session.StatusText = UiText.PresetImportFailedFile(Path.GetFileName(filePath));
        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("Preset import rejected for {FilePath}: {Details}", filePath, details);
        }

        _ui.Dialogs.ShowMessage(UiText.PresetImportFailed, $"{filePath}{Environment.NewLine}{Environment.NewLine}{details}");
    }

    private void RestoreSelection()
    {
        WithoutSelectionHandling(() => SelectedId = _session.ActivePreset.Id);
    }

    /// <summary>Changes <see cref="SelectedId"/> from code without treating it as the user switching presets.</summary>
    private void WithoutSelectionHandling(Action action)
    {
        var wasSuppressed = _suppressSelection;
        _suppressSelection = true;
        try
        {
            action();
        }
        finally
        {
            _suppressSelection = wasSuppressed;
        }
    }
}
