using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FilesCollector.Core;
using FilesCollector.Core.Reporting;
using FilesCollector.Presentation.Session;

namespace FilesCollector.Presentation;

/// <summary>
/// What the plan amounts to: the counters and size estimate under the tree, the pattern
/// notes of the "Filters" tab and the "Preview" tab.
/// </summary>
public sealed partial class PlanSummaryViewModel : ObservableObject
{
    /// <summary>Reports estimated above this size get a warning.</summary>
    private const long LargeReportBytes = 25L * 1024 * 1024;

    /// <summary>The preview lists this many files of the index.</summary>
    private const int PreviewItemLimit = 50;

    private readonly SessionState _session;
    private readonly PlanService _plan;
    private readonly PrefixPresetsViewModel _prefixPresets;

    public PlanSummaryViewModel(SessionState session, PlanService plan, PrefixPresetsViewModel prefixPresets)
    {
        _session = session;
        _plan = plan;
        _prefixPresets = prefixPresets;
        _plan.PlanChanged += (_, _) => OnPlanChanged();
        _plan.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlanService.IsCalculating))
            {
                OnPropertyChanged(nameof(IsRecalculating));
            }
        };
        _prefixPresets.StateChanged += (_, _) => UpdatePreview();
    }

    /// <summary>True while the plan is being calculated after a change ("Recalculating..." is shown).</summary>
    public bool IsRecalculating => _plan.IsCalculating;

    [ObservableProperty]
    private string summary = "Plan not calculated.";

    [ObservableProperty]
    private int fullCount;

    [ObservableProperty]
    private int signaturesCount;

    [ObservableProperty]
    private int listedCount;

    [ObservableProperty]
    private int excludedCount;

    [ObservableProperty]
    private string totalText = string.Empty;

    [ObservableProperty]
    private bool isLargeReport;

    [ObservableProperty]
    private string excludedByPatternsText = string.Empty;

    [ObservableProperty]
    private string notIncludedByPatternsText = string.Empty;

    [ObservableProperty]
    private string previewText = "Refresh the plan to preview the report structure.";

    /// <summary>Builds the preview of the report from the preset, the prefix and the plan.</summary>
    public void UpdatePreview()
    {
        if (!_session.HasActivePreset)
        {
            return;
        }

        var preset = _session.ActivePreset;
        var lines = new List<string>
        {
            "<!-- files-collector-report-preview: 1 -->",
            "# Files Collector report preview",
            string.Empty
        };
        if (!string.IsNullOrWhiteSpace(_prefixPresets.Content))
        {
            lines.Add(_prefixPresets.Content.TrimEnd());
            lines.Add(string.Empty);
        }

        lines.Add("## Report metadata");
        lines.Add($"preset: {preset.Name}");
        lines.Add($"prefix_preset: {_prefixPresets.SelectedName}");
        lines.Add($"root: {(preset.ScanOptions.RedactRootPath ? "<redacted>" : _session.ScanRoot)}");
        lines.Add(string.Empty);
        lines.Add("## File index");
        var plan = _plan.Current;
        if (plan is null)
        {
            lines.Add("Plan is not available.");
        }
        else
        {
            foreach (var item in plan.Items.Take(PreviewItemLimit))
            {
                lines.Add($"- [{item.Mode}] {item.RelativePath}{(item.Reason is null ? string.Empty : $" ({item.Reason})")}");
            }

            if (plan.Items.Count > PreviewItemLimit)
            {
                lines.Add($"- ... {plan.Items.Count - PreviewItemLimit} more item(s)");
            }
        }

        PreviewText = string.Join(Environment.NewLine, lines);
    }

    [RelayCommand]
    private void RefreshPreview()
    {
        UpdatePreview();
    }

    /// <summary>Recalculates the plan; everything that shows it follows.</summary>
    [RelayCommand]
    private void Refresh()
    {
        _plan.Invalidate();
    }

    private void OnPlanChanged()
    {
        var plan = _plan.Current;
        if (plan is null)
        {
            Summary = "Plan is unavailable until the inventory is loaded.";
            FullCount = 0;
            SignaturesCount = 0;
            ListedCount = 0;
            ExcludedCount = 0;
            TotalText = string.Empty;
            IsLargeReport = false;
            ExcludedByPatternsText = string.Empty;
            NotIncludedByPatternsText = string.Empty;
            UpdatePreview();
            return;
        }

        FullCount = plan.FullCount;
        SignaturesCount = plan.SignaturesCount;
        ListedCount = plan.ListedCount;
        ExcludedCount = plan.ExcludedCount;
        IsLargeReport = plan.EstimatedBytes > LargeReportBytes;
        var collectedFiles = plan.FullCount + plan.SignaturesCount + plan.ListedCount;
        TotalText = $"Report ~= {DisplayFormat.Size(plan.EstimatedBytes)} | {collectedFiles} file(s) | {DisplayFormat.Tokens(ReportFormat.EstimateTokens(plan.EstimatedBytes))}";
        var excludedByPatterns = plan.Items.Count(item => item.Reason == ReasonCodes.ExcludedPattern);
        ExcludedByPatternsText = excludedByPatterns > 0 ? $"Excluded by patterns: {excludedByPatterns} file(s)" : string.Empty;
        var notIncludedByPatterns = plan.Items.Count(item => item.Reason == ReasonCodes.NotIncludedPattern);
        NotIncludedByPatternsText = notIncludedByPatterns > 0 ? $"Not included by include patterns: {notIncludedByPatterns} file(s)" : string.Empty;
        var warning = IsLargeReport ? " · Large report warning" : string.Empty;
        var probing = _plan.PendingContentChecks > 0 ? $" · Checking contents of {_plan.PendingContentChecks} file(s)..." : string.Empty;
        Summary = $"Full: {plan.FullCount} · Signatures: {plan.SignaturesCount} · Listed: {plan.ListedCount} · Excluded: {plan.ExcludedCount} · Estimated: {DisplayFormat.Size(plan.EstimatedBytes)}{warning}{probing}";
        UpdatePreview();
    }
}
