namespace FilesCollector.Core.Settings;

/// <summary>Keeps the quick report (list and options) between runs.</summary>
public interface IQuickReportStore
{
    /// <summary>The stored state; <see cref="QuickReportState.Default"/> when there is none or it cannot be read.</summary>
    QuickReportState LoadQuickReport();

    /// <exception cref="IOException">The file could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The file could not be written.</exception>
    void SaveQuickReport(QuickReportState state);
}
