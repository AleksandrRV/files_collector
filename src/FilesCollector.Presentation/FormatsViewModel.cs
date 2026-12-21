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

    /// <summary>The language changed: the texts of the rows are read again.</summary>
    public void RefreshTexts()
    {
        foreach (var item in Items)
        {
            item.RefreshTexts();
        }
    }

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

    /// <summary>
    /// Brings the rows in line with the plan in place: rows are updated, inserted and
    /// removed, never all replaced, so a click in the table is not lost to a rebuilt grid.
    /// </summary>
    private void LoadItems(IReadOnlyDictionary<string, int> extensionCounts)
    {
        var preset = _session.ActivePreset;
        var rules = new Dictionary<string, ExtensionRule>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in preset.ExtensionRules)
        {
            // The last rule for an extension wins.
            rules[rule.Extension] = rule;
        }

        var extensions = extensionCounts.Keys
            .Concat(rules.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(extension => extension, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var wanted = new HashSet<string>(extensions, StringComparer.OrdinalIgnoreCase);
        for (var index = Items.Count - 1; index >= 0; index--)
        {
            if (!wanted.Contains(Items[index].Extension))
            {
                Items[index].Changed -= OnItemChanged;
                Items.RemoveAt(index);
            }
        }

        for (var index = 0; index < extensions.Length; index++)
        {
            var extension = extensions[index];
            var rule = rules.GetValueOrDefault(extension);
            var count = extensionCounts.GetValueOrDefault(extension);
            var enabled = rule?.Enabled ?? preset.ScanOptions.IncludeAllExtensions;
            var mode = rule?.Mode ?? preset.GlobalMode;
            var existingIndex = IndexOf(extension, index);
            if (existingIndex < 0)
            {
                var item = new ExtensionRuleItem(extension, count, enabled, mode);
                item.Changed += OnItemChanged;
                Items.Insert(index, item);
                continue;
            }

            if (existingIndex != index)
            {
                Items.Move(existingIndex, index);
            }

            Items[index].Update(count, enabled, mode);
        }
    }

    /// <summary>Position of the row for <paramref name="extension"/> at or after <paramref name="start"/>, or -1.</summary>
    private int IndexOf(string extension, int start)
    {
        for (var index = start; index < Items.Count; index++)
        {
            if (string.Equals(Items[index].Extension, extension, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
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
