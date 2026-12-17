using CommunityToolkit.Mvvm.ComponentModel;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FilesCollector.Presentation.Session;

namespace FilesCollector.Presentation;

/// <summary>
/// The "Formats" tab: the default mode and one row per file extension (found in the
/// inventory or named by a rule of the preset). Edits go to the working copy of the
/// active preset.
/// </summary>
public sealed partial class FormatsViewModel : ObservableObject
{
    private readonly SessionState _session;
    private readonly PlanService _plan;
    private bool _isLoading;

    public FormatsViewModel(SessionState session, PlanService plan)
    {
        _session = session;
        _plan = plan;
        _plan.PlanChanged += (_, _) => OnPlanChanged();
    }

    /// <summary>Raised when the user changed the default mode, "Include all extensions" or an extension row.</summary>
    public event EventHandler? Changed;

    public ObservableCollection<ExtensionRuleItem> Items { get; } = [];

    /// <summary>Mode of files without a path or extension rule (the preset's default mode).</summary>
    [ObservableProperty]
    private CollectionMode defaultMode = CollectionMode.Full;

    [ObservableProperty]
    private bool includeAllExtensions = true;

    /// <summary>Shows the settings of a newly activated preset without reporting them as changes.</summary>
    public void Load(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        _isLoading = true;
        try
        {
            DefaultMode = preset.GlobalMode;
            IncludeAllExtensions = preset.ScanOptions.IncludeAllExtensions;
        }
        finally
        {
            _isLoading = false;
        }
    }

    partial void OnDefaultModeChanged(CollectionMode value)
    {
        if (_isLoading || !_session.HasActivePreset)
        {
            return;
        }

        _session.ActivePreset.GlobalMode = value;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    partial void OnIncludeAllExtensionsChanged(bool value)
    {
        if (_isLoading || !_session.HasActivePreset)
        {
            return;
        }

        _session.ActivePreset.ScanOptions.IncludeAllExtensions = value;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The rows follow the extensions of the plan (an unavailable plan keeps the previous rows).</summary>
    private void OnPlanChanged()
    {
        if (_plan.Current is { } plan)
        {
            LoadItems(plan.ExtensionCounts);
        }
    }

    private void LoadItems(IReadOnlyDictionary<string, int> extensionCounts)
    {
        var preset = _session.ActivePreset;
        _isLoading = true;
        try
        {
            foreach (var item in Items)
            {
                item.Changed -= OnItemChanged;
            }

            Items.Clear();
            var extensions = extensionCounts.Keys
                .Concat(preset.ExtensionRules.Select(rule => rule.Extension))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(extension => extension, StringComparer.OrdinalIgnoreCase);
            foreach (var extension in extensions)
            {
                var rule = preset.ExtensionRules.LastOrDefault(item => string.Equals(item.Extension, extension, StringComparison.OrdinalIgnoreCase));
                var item = new ExtensionRuleItem(
                    extension,
                    extensionCounts.GetValueOrDefault(extension),
                    rule?.Enabled ?? preset.ScanOptions.IncludeAllExtensions,
                    rule?.Mode ?? preset.GlobalMode);
                item.Changed += OnItemChanged;
                Items.Add(item);
            }
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void OnItemChanged(object? sender, EventArgs e)
    {
        if (_isLoading || sender is not ExtensionRuleItem item)
        {
            return;
        }

        var preset = _session.ActivePreset;
        preset.ExtensionRules.RemoveAll(rule => string.Equals(rule.Extension, item.Extension, StringComparison.OrdinalIgnoreCase));
        // A rule is kept only when the row differs from what applies without it.
        if (item.Enabled != preset.ScanOptions.IncludeAllExtensions || item.Mode != preset.GlobalMode)
        {
            preset.ExtensionRules.Add(new ExtensionRule(item.Extension, item.Enabled, item.Mode));
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
