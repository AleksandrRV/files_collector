namespace FilesCollector.Presentation.Services;

/// <summary>The UI thread of the application.</summary>
public interface IUiDispatcher
{
    /// <summary>
    /// Queues <paramref name="action"/> to run on the UI thread later, after the current
    /// work; callbacks run in the order they were posted. Safe to call from any thread.
    /// </summary>
    void Post(Action action);
}
