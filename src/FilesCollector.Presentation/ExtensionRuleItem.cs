using CommunityToolkit.Mvvm.ComponentModel;
using FilesCollector.Core.Rules;
using FilesCollector.Presentation.Localization;

namespace FilesCollector.Presentation;

/// <summary>One row of the "Formats" table: an extension, its file count, whether it is used and its mode.</summary>
public sealed partial class ExtensionRuleItem : ObservableObject
{
    private bool _isUpdating;

    public ExtensionRuleItem(string extension, int count, bool enabled, CollectionMode mode)
    {
        Extension = extension;
        this.count = count;
        this.enabled = enabled;
        this.mode = mode;
    }

    public string Extension { get; }

    /// <summary>The name of the mode list of this row for screen readers ("Mode for .png").</summary>
    public string ModeAccessibleName => UiText.ModeFor(Extension);

    [ObservableProperty]
    private int count;

    [ObservableProperty]
    private bool enabled;

    [ObservableProperty]
    private CollectionMode mode;

    /// <summary>Raised when the user changes <see cref="Enabled"/> or <see cref="Mode"/>.</summary>
    public event EventHandler? Changed;

    /// <summary>The language changed: the texts of the row are read again.</summary>
    public void RefreshTexts()
    {
        OnPropertyChanged(nameof(ModeAccessibleName));
    }

    /// <summary>
    /// Shows new values from the plan without reporting them as a user change. The row stays
    /// the same object, so the table keeps its selection, focus and scroll position.
    /// </summary>
    public void Update(int newCount, bool newEnabled, CollectionMode newMode)
    {
        _isUpdating = true;
        try
        {
            Count = newCount;
            Enabled = newEnabled;
            Mode = newMode;
        }
        finally
        {
            _isUpdating = false;
        }
    }

    partial void OnEnabledChanged(bool value)
    {
        if (!_isUpdating)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    partial void OnModeChanged(CollectionMode value)
    {
        if (!_isUpdating)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
