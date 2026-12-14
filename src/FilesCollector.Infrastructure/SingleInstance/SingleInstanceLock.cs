namespace FilesCollector.Infrastructure.SingleInstance;

/// <summary>
/// Ownership of the named mutex that marks the running instance.
/// </summary>
/// <remarks>
/// A mutex belongs to the thread that acquired it: dispose the lock on the same thread
/// (in the application, the UI thread). If the process ends without disposing it, the
/// operating system releases the mutex, so a crash never blocks the next start.
/// </remarks>
public sealed class SingleInstanceLock : IDisposable
{
    // The mutex is visible only to the current user and the current logon session.
    private static readonly NamedWaitHandleOptions MutexOptions = new()
    {
        CurrentUserOnly = true,
        CurrentSessionOnly = true
    };

    private readonly Mutex _mutex;
    private bool _disposed;

    private SingleInstanceLock(Mutex mutex, bool previousOwnerTerminated)
    {
        _mutex = mutex;
        PreviousOwnerTerminated = previousOwnerTerminated;
    }

    /// <summary>
    /// True when the previous owner ended without releasing the mutex (it crashed or was killed)
    /// and the mutex outlived it because another process had it open, for example an instance
    /// that was waiting for the answer. When the crashed process was the only one, the operating
    /// system deletes the mutex and the next instance simply creates a new one.
    /// </summary>
    public bool PreviousOwnerTerminated { get; }

    /// <summary>
    /// Acquires the mutex without waiting.
    /// </summary>
    /// <returns>The lock, or <see langword="null"/> when another instance owns the mutex.</returns>
    /// <exception cref="UnauthorizedAccessException">An object with this name exists but this user cannot open it.</exception>
    /// <exception cref="WaitHandleCannotBeOpenedException">An object of another type has this name.</exception>
    /// <exception cref="IOException">The operating system could not create the mutex.</exception>
    public static SingleInstanceLock? TryAcquire(string mutexName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mutexName);

        var mutex = new Mutex(initiallyOwned: false, mutexName, MutexOptions, out _);
        try
        {
            if (mutex.WaitOne(TimeSpan.Zero))
            {
                return new SingleInstanceLock(mutex, previousOwnerTerminated: false);
            }
        }
        catch (AbandonedMutexException)
        {
            // The ownership has passed to this thread.
            return new SingleInstanceLock(mutex, previousOwnerTerminated: true);
        }
        catch (Exception)
        {
            mutex.Dispose();
            throw;
        }

        mutex.Dispose();
        return null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Called on a thread that does not own the mutex. The operating system releases it
            // when the owning thread ends; closing the handle below is all that can be done here.
        }
        finally
        {
            _mutex.Dispose();
        }
    }
}
