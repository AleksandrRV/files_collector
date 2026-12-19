using System.Diagnostics;
using FilesCollector.Core.Reporting;

namespace FilesCollector.Infrastructure.Reporting;

/// <summary>
/// Passes report progress on at most once per interval: a report of thousands of small
/// files would otherwise post thousands of updates to the UI thread. The first and the
/// last file are always reported.
/// </summary>
internal sealed class ReportProgressThrottle
{
    private readonly IProgress<ReportGenerationProgress>? _progress;
    private readonly int _total;
    private readonly TimeSpan _interval;
    private readonly ExportStage _stage;
    private long _lastReportTimestamp;
    private bool _hasReported;

    public ReportProgressThrottle(IProgress<ReportGenerationProgress>? progress, int total, TimeSpan interval, ExportStage stage = ExportStage.Report)
    {
        _progress = progress;
        _total = total;
        _interval = interval;
        _stage = stage;
    }

    public void Report(int completed, string currentPath)
    {
        if (_progress is null)
        {
            return;
        }

        var now = Stopwatch.GetTimestamp();
        if (_hasReported && completed < _total && Stopwatch.GetElapsedTime(_lastReportTimestamp, now) < _interval)
        {
            return;
        }

        _hasReported = true;
        _lastReportTimestamp = now;
        _progress.Report(new ReportGenerationProgress(completed, _total, currentPath, _stage));
    }
}
