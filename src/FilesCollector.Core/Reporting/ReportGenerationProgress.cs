namespace FilesCollector.Core.Reporting;

/// <param name="Stage">What the files are being processed for.</param>
public sealed record ReportGenerationProgress(int CompletedFiles, int TotalFiles, string CurrentPath, ExportStage Stage = ExportStage.Report);

/// <summary>The part of an export a progress message belongs to.</summary>
public enum ExportStage
{
    /// <summary>Files are read and rendered into the report.</summary>
    Report,

    /// <summary>Original files are copied into a ZIP archive.</summary>
    Archive,

    /// <summary>The pages of a PDF are written (the "files" are pages).</summary>
    Pdf
}
