using FilesCollector.Core;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Prefixes;
using FilesCollector.Core.Reporting;
using FilesCollector.Core.Secrets;
using FilesCollector.Core.Settings;
using FilesCollector.Infrastructure.FileSystem;
using FilesCollector.Infrastructure.Ignore;
using FilesCollector.Infrastructure.Pdf;
using FilesCollector.Infrastructure.Inventory;
using FilesCollector.Infrastructure.Settings;
using FilesCollector.Infrastructure.Prefixes;
using FilesCollector.Infrastructure.Presets;
using FilesCollector.Infrastructure.Reporting;
using FilesCollector.Infrastructure.Reporting.Targets;
using FilesCollector.Infrastructure.Secrets;
using Microsoft.Extensions.DependencyInjection;

namespace FilesCollector.Infrastructure;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFilesCollectorInfrastructure(this IServiceCollection services, string executablePath)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);

        services.AddSingleton<IAppPaths>(_ => new AppPaths(executablePath));
        services.AddSingleton<IScanRootProvider, ScanRootProvider>();
        services.AddSingleton<IFileSystem, WindowsFileSystem>();
        services.AddSingleton<IFileInventoryStore, JsonFileInventoryStore>();
        services.AddSingleton<CollectionPlanner>();
        services.AddSingleton<ICollectionPlanner>(provider => provider.GetRequiredService<CollectionPlanner>());
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IReportWriter, MarkdownReportWriter>();
        services.AddSingleton<IReportTargetFactory, ReportTargetFactory>();
        services.AddSingleton<IArchiveExporter, ZipArchiveExporter>();
        services.AddSingleton<MonospaceFontLocator>();
        services.AddSingleton<IPdfReportExporter, PdfReportExporter>();
        services.AddSingleton<IFileContentProbe, SampledFileContentProbe>();
        services.AddSingleton<ISecretScanner, FileSecretScanner>();
        services.AddSingleton<IGitIgnoreLoader, GitIgnoreLoader>();
        services.AddSingleton<IGitIgnoreWatcher, GitIgnoreWatcher>();
        services.AddSingleton<IPresetRepository, JsonPresetRepository>();
        services.AddSingleton<IPrefixPresetRepository, JsonPrefixPresetRepository>();
        // One store for the session and the settings: both live in settings.json.
        services.AddSingleton<JsonAppSessionStore>();
        services.AddSingleton<IAppSessionStore>(provider => provider.GetRequiredService<JsonAppSessionStore>());
        services.AddSingleton<IAppSettingsStore>(provider => provider.GetRequiredService<JsonAppSessionStore>());
        services.AddSingleton<IQuickReportStore>(provider => provider.GetRequiredService<JsonAppSessionStore>());
        return services;
    }
}
