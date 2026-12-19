using FilesCollector.Presentation.Session;
using Microsoft.Extensions.DependencyInjection;

namespace FilesCollector.Presentation;

public static class PresentationServiceCollectionExtensions
{
    /// <summary>
    /// Registers the view models of the main window and the state they share, one instance
    /// each. The caller registers the platform services (<see cref="Services.UiServices"/>
    /// and <see cref="Services.IDialogService"/>), logging, and the Core and Infrastructure
    /// services.
    /// </summary>
    public static IServiceCollection AddFilesCollectorPresentation(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<SessionState>();
        services.AddSingleton<InventoryService>();
        services.AddSingleton<PlanService>();
        services.AddSingleton<GitIgnoreService>();
        services.AddSingleton<ToastViewModel>();
        services.AddSingleton<ReportClipboard>();
        services.AddSingleton<PrefixPresetsViewModel>();
        services.AddSingleton<PresetsViewModel>();
        services.AddSingleton<FiltersViewModel>();
        services.AddSingleton<FormatsViewModel>();
        services.AddSingleton<TreeViewModel>();
        services.AddSingleton<SearchViewModel>();
        services.AddSingleton<FilesCollector.Core.Planning.QuickReportPlanner>();
        services.AddSingleton<QuickReportViewModel>();
        services.AddSingleton<PlanSummaryViewModel>();
        services.AddSingleton<HistoryViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<ExportViewModel>();
        services.AddSingleton<MainWindowViewModel>();
        return services;
    }
}
