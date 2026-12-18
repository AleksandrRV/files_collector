using CommunityToolkit.Mvvm.ComponentModel;
using FilesCollector.Presentation.Services;

namespace FilesCollector.Presentation;

/// <summary>
/// The short notice in the corner of the window ("Report created…", "Copied…"). It hides
/// itself after a few seconds; a new notice replaces the current one and starts the time again.
/// </summary>
public sealed partial class ToastViewModel : ObservableObject, IDisposable
{
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(6);

    private readonly IUiDispatcher _dispatcher;
    private readonly object _timerLock = new();
    private Timer? _timer;
    private int _generation;

    public ToastViewModel(UiServices ui)
    {
        ArgumentNullException.ThrowIfNull(ui);
        _dispatcher = ui.Dispatcher;
    }

    [ObservableProperty]
    private bool isVisible;

    [ObservableProperty]
    private string text = string.Empty;

    /// <summary>Shows <paramref name="message"/>. Called on the UI thread.</summary>
    public void Show(string message)
    {
        Text = message;
        IsVisible = true;
        lock (_timerLock)
        {
            _timer?.Dispose();
            var generation = ++_generation;
            // Only the timer of the latest notice may hide it.
            _timer = new Timer(_ => _dispatcher.Post(() => HideIfCurrent(generation)), null, Duration, Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose()
    {
        lock (_timerLock)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    private void HideIfCurrent(int generation)
    {
        lock (_timerLock)
        {
            if (generation != _generation)
            {
                return;
            }
        }

        IsVisible = false;
    }
}
