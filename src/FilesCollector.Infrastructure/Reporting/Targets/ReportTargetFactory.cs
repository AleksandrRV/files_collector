using FilesCollector.Core;
using FilesCollector.Core.Reporting;

namespace FilesCollector.Infrastructure.Reporting.Targets;

public sealed class ReportTargetFactory : IReportTargetFactory
{
    private readonly IAppPaths _appPaths;

    public ReportTargetFactory(IAppPaths appPaths)
    {
        _appPaths = appPaths;
    }

    public IReportTarget CreateOutputsFileTarget()
    {
        return new FileReportTarget(_appPaths.OutputsDirectory);
    }

    public IReportTarget CreateZipTarget(string zipPath)
    {
        return new ZipReportTarget(zipPath);
    }

    public ITextReportTarget CreateTextTarget(long maxBytes = long.MaxValue)
    {
        return new TextReportTarget(maxBytes);
    }
}
