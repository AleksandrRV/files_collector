using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FilesCollector.Core.Prefixes;
using FilesCollector.Presentation.Localization;
using FilesCollector.Presentation.Services;
using Microsoft.Extensions.Logging;

namespace FilesCollector.Presentation;

public sealed partial class PrefixPresetsViewModel : ObservableObject
{
    private readonly IPrefixPresetRepository _repository;
    private readonly IDialogService _dialogs;
    private readonly ILogger<PrefixPresetsViewModel>? _logger;
    private PrefixPreset? _activePreset;
    private string _savedContent = string.Empty;
    private bool _suppressSelection;

    public PrefixPresetsViewModel(IPrefixPresetRepository repository, IDialogService dialogs, ILogger<PrefixPresetsViewModel>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(dialogs);
        _repository = repository;
        _dialogs = dialogs;
        _logger = logger;
        LoadItems();
    }

    public ObservableCollection<PrefixPresetListItem> Items { get; } = [];

    [ObservableProperty]
    private Guid? selectedId;

    [ObservableProperty]
    private string content = string.Empty;

    [ObservableProperty]
    private bool isDirty;

    /// <summary>The prefix name a report writes when no prefix preset is chosen; reports stay English (decision 9).</summary>
    public const string NoPrefixReportName = "No prefix";

    /// <summary>The name of the chosen prefix preset as the interface shows it ("No prefix" in its language when none is chosen).</summary>
    public string SelectedName => _activePreset?.Name ?? UiText.NoPrefix;

    /// <summary>The name of the chosen prefix preset as a report writes it: always English when none is chosen.</summary>
    public string ReportName => _activePreset?.Name ?? NoPrefixReportName;

    /// <summary>The language changed: the name shown without a prefix preset is read again.</summary>
    public void RefreshTexts()
    {
        OnPropertyChanged(nameof(SelectedName));
    }

    public bool HasSelection => _activePreset is not null;

    /// <summary>The selection, the content or the saved state changed.</summary>
    public event EventHandler? StateChanged;

    [RelayCommand]
    private void ClearSelection()
    {
        Select(null);
    }

    public bool Select(Guid? id)
    {
        if (_activePreset?.Id == id)
        {
            return true;
        }

        if (!ConfirmLeavingCurrent())
        {
            return false;
        }

        Activate(id is null ? null : _repository.Get(id.Value));
        return true;
    }

    [RelayCommand]
    private void New()
    {
        if (!ConfirmLeavingCurrent())
        {
            return;
        }

        var name = RequestName(UiText.NewPrefixPreset, UiText.PrefixPresetName, string.Empty, currentId: null);
        if (name is null)
        {
            return;
        }

        var now = DateTimeOffset.Now;
        var preset = new PrefixPreset
        {
            Id = Guid.NewGuid(),
            Name = name,
            Content = string.Empty,
            CreatedAt = now,
            UpdatedAt = now
        };
        if (!ExecuteSave(() => _repository.Save(preset)))
        {
            return;
        }

        LoadItems();
        Activate(_repository.Get(preset.Id) ?? preset);
    }

    [RelayCommand]
    private void Save()
    {
        SaveCurrent();
    }
    [RelayCommand]
    private void SaveAs()
    {
        var name = RequestName(UiText.SavePrefixPreset, UiText.NewPrefixPresetName, SelectedName, currentId: null);
        if (name is null)
        {
            return;
        }

        var now = DateTimeOffset.Now;
        var preset = new PrefixPreset
        {
            Id = Guid.NewGuid(),
            Name = name,
            Content = Content,
            CreatedAt = now,
            UpdatedAt = now
        };
        if (!ExecuteSave(() => _repository.Save(preset)))
        {
            return;
        }

        LoadItems();
        Activate(_repository.Get(preset.Id) ?? preset);
    }

    [RelayCommand(CanExecute = nameof(CanModifySelected))]
    private void Rename()
    {
        if (_activePreset is null)
        {
            return;
        }

        var name = RequestName(UiText.RenamePrefixPreset, UiText.PrefixPresetName, _activePreset.Name, _activePreset.Id);
        if (name is null)
        {
            return;
        }

        RenameCurrent(name);
    }

    [RelayCommand(CanExecute = nameof(CanModifySelected))]
    private void Delete()
    {
        if (_activePreset is null)
        {
            return;
        }

        if (!_dialogs.Confirm(UiText.DeletePrefixPreset, UiText.DeletePrefixPresetCannotUndone(_activePreset.Name), DialogSeverity.Warning))
        {
            return;
        }

        if (!ExecuteSave(() => _repository.Delete(_activePreset.Id)))
        {
            return;
        }

        LoadItems();
        Activate(null);
    }

    [RelayCommand]
    private void Discard()
    {
        Activate(_activePreset is null ? null : _repository.Get(_activePreset.Id));
    }

    partial void OnSelectedIdChanged(Guid? value)
    {
        if (_suppressSelection)
        {
            return;
        }

        if (!Select(value))
        {
            RestoreSelection();
        }
    }

    partial void OnContentChanged(string value)
    {
        IsDirty = _activePreset is not null && !string.Equals(value, _savedContent, StringComparison.Ordinal);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RevertContent()
    {
        Content = _savedContent;
        IsDirty = false;
    }

    private bool CanModifySelected()
    {
        return _activePreset is not null;
    }

    /// <summary>
    /// Asks what to do with unsaved prefix changes. Returns <c>false</c> when the user
    /// cancels or saving fails, so the caller (switching presets, closing the
    /// application) must not continue.
    /// </summary>
    public bool ConfirmLeavingCurrent()
    {
        if (!IsDirty)
        {
            return true;
        }

        switch (_dialogs.AskToSaveChanges(UiText.UnsavedPrefixChanges, UiText.SaveChangesPrefixPreset(SelectedName)))
        {
            case UnsavedChangesDecision.Save:
                return SaveCurrent();
            case UnsavedChangesDecision.Discard:
                // Revert to the saved content so the next Select() does not ask again.
                RevertContent();
                return true;
            default:
                return false;
        }
    }

    private bool SaveCurrent()
    {
        if (_activePreset is null)
        {
            return true;
        }

        return ExecuteSave(() =>
        {
            _activePreset.Content = Content;
            _repository.Save(_activePreset);
            Activate(_repository.Get(_activePreset.Id) ?? _activePreset);
            LoadItems();
        });
    }

    /// <summary>
    /// Renames the stored prefix preset only; unsaved content stays unsaved, as with
    /// presets (a rename must not save other changes implicitly).
    /// </summary>
    private void RenameCurrent(string newName)
    {
        if (_activePreset is null)
        {
            return;
        }

        var activePreset = _activePreset;
        ExecuteSave(() =>
        {
            var stored = _repository.Get(activePreset.Id) ?? throw new InvalidOperationException("The prefix preset is no longer available.");
            stored.Name = newName;
            _repository.Save(stored);
            activePreset.Name = newName;
            LoadItems();
            OnPropertyChanged(nameof(SelectedName));
            StateChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private bool ExecuteSave(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
        {
            // The details (type, stack trace) go to the log; the user gets the message.
            _logger?.LogError(exception, "The prefix preset operation failed.");
            ReportError(UiText.PrefixPresetOperationFailed(exception.Message));
            return false;
        }
    }

    private void ReportError(string message)
    {
        _dialogs.ShowMessage("Files Collector", message);
    }

    private void LoadItems()
    {
        // Clearing Items resets the bound ComboBox selection; suppress the
        // SelectedId feedback loop so rebuilding the list never triggers
        // ConfirmLeavingCurrent()/Activate(null) in the middle of a save.
        _suppressSelection = true;
        try
        {
            Items.Clear();
            foreach (var preset in _repository.GetAll())
            {
                Items.Add(new PrefixPresetListItem(preset.Id, preset.Name));
            }
        }
        finally
        {
            // Re-assert the active selection: clearing Items pushes null into the
            // SelectedValue binding (and the backing field) even when suppressed.
            SelectedId = _activePreset?.Id;
            _suppressSelection = false;
        }
    }

    private void Activate(PrefixPreset? preset)
    {
        _activePreset = preset;
        _savedContent = preset?.Content ?? string.Empty;
        _suppressSelection = true;
        try
        {
            SelectedId = preset?.Id;
            Content = _savedContent;
        }
        finally
        {
            _suppressSelection = false;
        }

        IsDirty = false;
        OnPropertyChanged(nameof(SelectedName));
        OnPropertyChanged(nameof(HasSelection));
        RenameCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Asks for a name; the dialog shows why a name cannot be used as it is typed. Returns the
    /// name trimmed, or <see langword="null"/> when cancelled (or, with a dialog that does not
    /// check, invalid: the reason is shown).
    /// </summary>
    private string? RequestName(string title, string prompt, string initialName, Guid? currentId)
    {
        var name = _dialogs.PromptForText(title, prompt, initialName, text => PrefixPresetNameValidator.Validate(text, Items, currentId));
        if (name is null)
        {
            return null;
        }

        var validationError = PrefixPresetNameValidator.Validate(name, Items, currentId);
        if (validationError is not null)
        {
            ReportError(validationError);
            return null;
        }

        return name.Trim();
    }

    private void RestoreSelection()
    {
        _suppressSelection = true;
        try
        {
            SelectedId = _activePreset?.Id;
        }
        finally
        {
            _suppressSelection = false;
        }
    }
}
