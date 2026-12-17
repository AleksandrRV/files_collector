using FilesCollector.Core;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Prefixes;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Reporting;
using FilesCollector.Core.Settings;
using FilesCollector.Infrastructure;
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
    IDialogService PrefixDialogs);

/// <summary>
/// Puts the view models together the way the application does
/// (<see cref="PresentationServiceCollectionExtensions.AddFilesCollectorPresentation"/>),
/// so every test also checks that the registrations form a complete graph.
/// </summary>
public static class TestComposition
{
    public static ServiceProvider Build(PresentationDependencies dependencies)
    {
        ArgumentNullException.ThrowIfNull(dependencies);
        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton(dependencies.AppPaths);
        services.AddSingleton<IScanRootProvider>(new ScanRootProvider(dependencies.AppPaths));
        services.AddSingleton(dependencies.FileSystem);
        services.AddSingleton(dependencies.InventoryStore);
        services.AddSingleton(new CollectionPlanner(dependencies.FileSystem));
        services.AddSingleton(dependencies.ReportWriter);
        services.AddSingleton(dependencies.PresetRepository);
        services.AddSingleton(dependencies.AppSessionStore);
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
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }
}
