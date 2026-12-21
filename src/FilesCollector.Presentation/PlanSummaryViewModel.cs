using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FilesCollector.Core;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Reporting;
using FilesCollector.Core.Rules;
using FilesCollector.Presentation.Session;

namespace FilesCollector.Presentation;

/// <summary>
/// What the plan amounts to: the counters and size estimate under the tree, the pattern
/// notes of the "Filters" tab, the heaviest files and the "Preview" tab.
/// </summary>
public sealed partial class PlanSummaryViewModel : ObservableObject
{
    /// <summary>Reports estimated above this size get a warning.</summary>
    private const long LargeReportBytes = 25L * 1024 * 1024;

    /// <summary>The preview lists this many files of the index.</summary>
    private const int PreviewItemLimit = 50;

    /// <summary>"Heaviest files" lists this many files.</summary>
    public const int HeavyFileLimit = 20;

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

    /// <summary>
    /// The files whose content takes the most of the report (<c>Full</c> and <c>Signatures</c>),
    /// largest first, at most <see cref="HeavyFileLimit"/>; each can be excluded in one click.
    /// </summary>
    public ObservableCollection<HeavyFileItem> HeaviestFiles { get; } = [];

    /// <summary>Whether <see cref="HeaviestFiles"/> has any file.</summary>
    public bool HasHeaviestFiles => HeaviestFiles.Count > 0;

    /// <summary>"Exclude" next to a heavy file: the window sets the rule (it can be undone).</summary>
    public event EventHandler<string>? FileExclusionRequested;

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
    private string previewText = "The preview appears when the plan is ready.";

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

    /// <summary>
    /// The heaviest files of <paramref name="plan"/>: files whose content goes into the report,
    /// largest first (equal sizes by path), at most <paramref name="limit"/>.
    /// </summary>
    public static IReadOnlyList<HeavyFileItem> GetHeaviestFiles(CollectionPlan plan, int limit = HeavyFileLimit)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var total = plan.EstimatedBytes;
        return plan.Items
            .Where(item => item.Mode is CollectionMode.Full or CollectionMode.Signatures && item.SizeBytes > 0)
            .OrderByDescending(item => item.SizeBytes)
            .ThenBy(item => item.RelativePath, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(item => new HeavyFileItem(item.RelativePath, item.Mode, item.SizeBytes ?? 0, total))
            .ToList();
    }

    /// <summary>Excludes a file of <see cref="HeaviestFiles"/> from the report.</summary>
    [RelayCommand]
    private void ExcludeHeavyFile(HeavyFileItem? item)
    {
        if (item is not null)
        {
            FileExclusionRequested?.Invoke(this, item.RelativePath);
        }
    }

    private void UpdateHeaviestFiles(CollectionPlan? plan)
    {
        var items = plan is null ? [] : GetHeaviestFiles(plan);
        if (HeaviestFiles.SequenceEqual(items))
        {
            return;
        }

        HeaviestFiles.Clear();
        foreach (var item in items)
        {
            HeaviestFiles.Add(item);
        }

        OnPropertyChanged(nameof(HasHeaviestFiles));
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
            UpdateHeaviestFiles(null);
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
        UpdateHeaviestFiles(plan);
        UpdatePreview();
    }
}

/// <summary>A file of "Heaviest files": its size, the tokens it adds and its share of the report.</summary>
public sealed record HeavyFileItem(string RelativePath, CollectionMode Mode, long SizeBytes, long TotalBytes)
{
    /// <summary>The estimated number of tokens of the file's content.</summary>
    public long Tokens => ReportFormat.EstimateTokens(SizeBytes);

    /// <summary>The file's share of the content of the report, 0 to 1.</summary>
    public double Share => TotalBytes > 0 ? Math.Min(1, (double)SizeBytes / TotalBytes) : 0;

    public string TokensText => DisplayFormat.Tokens(Tokens);

    public string SizeText => DisplayFormat.Size(SizeBytes);

    public string ShareText => Share switch
    {
        >= 0.995 => "100%",
        >= 0.1 => $"{Share * 100:F0}%",
        >= 0.001 => $"{Share * 100:F1}%",
        _ => $"<{0.1:F1}%"
    };

    /// <summary>The bar width of the share, 0 to 100.</summary>
    public double SharePercent => Share * 100;

    public string ModeText => Mode == CollectionMode.Signatures ? "Signatures" : "Full";

    public string FileName => RelativePath[(RelativePath.LastIndexOf('/') + 1)..];
}
