using System.Windows.Threading;
using FilesCollector.Presentation.Services;

namespace FilesCollector.App.Services;

/// <summary>Queues work on the dispatcher of the UI thread.</summary>
internal sealed class WpfUiDispatcher : IUiDispatcher
{
    private readonly Dispatcher _dispatcher;

    public WpfUiDispatcher(Dispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        _dispatcher = dispatcher;
    }

    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        // Same priority as SynchronizationContext.Post on the UI thread. After the dispatcher
        // has shut down (the application is exiting) the call is ignored.
        _dispatcher.BeginInvoke(DispatcherPriority.Normal, action);
    }
}
