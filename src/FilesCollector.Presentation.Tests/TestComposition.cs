using FilesCollector.Core;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Prefixes;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Reporting;
using FilesCollector.Core.Settings;
using FilesCollector.Infrastructure;
using FilesCollector.Core.Ignore;
using FilesCollector.Infrastructure.Ignore;
using FilesCollector.Infrastructure.Reporting;
using FilesCollector.Infrastructure.Reporting.Targets;
using FilesCollector.Presentation.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilesCollector.Presentation.Tests;

/// <summary>The infrastructure and platform services the view models run on in a test.</summary>
public sealed record PresentationDependencies(
    IAppPaths AppPaths,
    IFileSystem FileSystem,
    IFileInventoryStore InventoryStore,
    IReportWriter ReportWriter,
    IPresetRepository PresetRepository,
    IAppSessionStore AppSessionStore,
    IPrefixPresetRepository PrefixPresetRepository,
    IFileContentProbe ContentProbe,
    UiServices Ui,
    IDialogService PrefixDialogs,
    ICollectionPlanner? Planner = null,
    IAppSettingsStore? AppSettingsStore = null,
    IReportTargetFactory? ReportTargets = null,
    IArchiveExporter? ArchiveExporter = null,
    IGitIgnoreLoader? GitIgnoreLoader = null,
    IGitIgnoreWatcher? GitIgnoreWatcher = null,
    IPdfReportExporter? PdfExporter = null,
    IScanRootProvider? ScanRootProvider = null,
    FilesCollector.Core.Secrets.ISecretScanner? SecretScanner = null);

/// <summary>
/// Puts the view models together the way the application does
/// (<see cref="PresentationServiceCollectionExtensions.AddFilesCollectorPresentation"/>),
/// so every test also checks that the registrations form a complete graph.
/// </summary>
public static class TestComposition
{
    /// <param name="dependencies">Infrastructure and platform services.</param>
    /// <param name="planDelay">The pause before the plan is calculated; zero unless a test checks the pause.</param>
    public static ServiceProvider Build(PresentationDependencies dependencies, TimeSpan? planDelay = null)
    {
        ArgumentNullException.ThrowIfNull(dependencies);
        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton(dependencies.AppPaths);
        services.AddSingleton(dependencies.ScanRootProvider ?? new ScanRootProvider(dependencies.AppPaths));
        services.AddSingleton(dependencies.SecretScanner ?? new FilesCollector.Infrastructure.Secrets.FileSecretScanner());
        services.AddSingleton(dependencies.FileSystem);
        services.AddSingleton(dependencies.InventoryStore);
        services.AddSingleton(dependencies.Planner ?? new CollectionPlanner(dependencies.FileSystem));
        services.AddSingleton(dependencies.ReportWriter);
        services.AddSingleton(dependencies.PresetRepository);
        services.AddSingleton(dependencies.AppSessionStore);
        // The application keeps the session and the settings in one store (settings.json).
        services.AddSingleton(dependencies.AppSettingsStore
            ?? dependencies.AppSessionStore as IAppSettingsStore
            ?? throw new ArgumentException("No settings store: pass AppSettingsStore or a session store that also stores the settings.", nameof(dependencies)));
        services.AddSingleton(dependencies.AppSessionStore as IQuickReportStore
            ?? throw new ArgumentException("No quick report store: pass a session store that also keeps the quick report.", nameof(dependencies)));
        services.AddSingleton(dependencies.ReportTargets ?? new ReportTargetFactory(dependencies.AppPaths));
        services.AddSingleton(dependencies.ArchiveExporter ?? new ZipArchiveExporter(dependencies.AppPaths, new SystemClock(), dependencies.ReportWriter));
        services.AddSingleton(dependencies.GitIgnoreLoader ?? new GitIgnoreLoader(NullLogger<GitIgnoreLoader>.Instance));
        services.AddSingleton(dependencies.PdfExporter ?? new PdfReportExporter(dependencies.AppPaths, new SystemClock(), dependencies.ReportWriter, new FilesCollector.Infrastructure.Pdf.MonospaceFontLocator()));
        services.AddSingleton(dependencies.GitIgnoreWatcher ?? new GitIgnoreWatcher());
        services.AddSingleton(dependencies.PrefixPresetRepository);
        services.AddSingleton(dependencies.ContentProbe);
        services.AddSingleton(dependencies.Ui);
        services.AddSingleton(dependencies.Ui.Dialogs);
        services.AddSingleton(dependencies.Ui.Dispatcher);
        services.AddFilesCollectorPresentation();
        // The prefix presets get their own dialog double, so a test can answer the prefix
        // questions differently from the preset questions. The last registration wins.
        services.AddSingleton(provider => new PrefixPresetsViewModel(
            provider.GetRequiredService<IPrefixPresetRepository>(),
            dependencies.PrefixDialogs));
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        // Set before the main view model is created: it asks for the first plan at once.
        provider.GetRequiredService<FilesCollector.Presentation.Session.PlanService>().Delay = planDelay ?? TimeSpan.Zero;
        // A changed .gitignore is loaded again after a short pause, not after the application's.
        provider.GetRequiredService<FilesCollector.Presentation.Session.GitIgnoreService>().ChangeDelay = TimeSpan.FromMilliseconds(20);
        // Same number of retries as in the application, without the wait.
        var clipboard = provider.GetRequiredService<ReportClipboard>();
        clipboard.RetryDelays = clipboard.RetryDelays.Select(_ => TimeSpan.FromMilliseconds(1)).ToArray();
        return provider;
    }
}
