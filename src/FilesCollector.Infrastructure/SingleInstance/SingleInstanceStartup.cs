namespace FilesCollector.Infrastructure.SingleInstance;

public enum SingleInstanceRole
{
    /// <summary>This process is the only instance for its data directory and should start normally.</summary>
    Primary,

    /// <summary>Another instance is running and has shown its window; this process should exit.</summary>
    ActivatedExisting,

    /// <summary>Another instance is running but did not answer in time; this process should report it and exit.</summary>
    ExistingNotResponding,

    /// <summary>Another instance is running but could not show its window; this process should report it and exit.</summary>
    ExistingActivationFailed
}

public sealed class SingleInstanceStartupResult
{
    private SingleInstanceStartupResult(SingleInstanceRole role, SingleInstanceLock? instanceLock, Exception? lockError)
    {
        Role = role;
        Lock = instanceLock;
        LockError = lockError;
    }

    public SingleInstanceRole Role { get; }

    /// <summary>
    /// The lock of the primary instance; dispose it on the thread that called
    /// <see cref="SingleInstanceStartup.Run"/>. <see langword="null"/> for other roles, and for a
    /// primary instance started without protection (see <see cref="LockError"/>).
    /// </summary>
    public SingleInstanceLock? Lock { get; }

    /// <summary>
    /// Why the single-instance check could not be made. The process then starts as the primary
    /// instance without protection: refusing to start because of the check would be worse.
    /// </summary>
    public Exception? LockError { get; }

    internal static SingleInstanceStartupResult Primary(SingleInstanceLock instanceLock) => new(SingleInstanceRole.Primary, instanceLock, null);

    internal static SingleInstanceStartupResult PrimaryWithoutLock(Exception lockError) => new(SingleInstanceRole.Primary, null, lockError);

    internal static SingleInstanceStartupResult Secondary(SingleInstanceRole role) => new(role, null, null);
}

/// <summary>
/// Decides at startup whether this process is the only instance, and otherwise asks the
/// running instance to show its window.
/// </summary>
public static class SingleInstanceStartup
{
    public static readonly TimeSpan DefaultActivationTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Call on the thread that will dispose the returned lock (the UI thread). The call blocks
    /// for at most about <paramref name="activationTimeout"/> when another instance is running.
    /// </summary>
    public static SingleInstanceStartupResult Run(SingleInstanceIdentity identity, TimeSpan activationTimeout, Action<int>? allowSetForeground = null)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(activationTimeout, TimeSpan.Zero);

        SingleInstanceLock? instanceLock;
        try
        {
            instanceLock = SingleInstanceLock.TryAcquire(identity.MutexName);
        }
        catch (Exception exception) when (IsLockFailure(exception))
        {
            return SingleInstanceStartupResult.PrimaryWithoutLock(exception);
        }

        if (instanceLock is not null)
        {
            return SingleInstanceStartupResult.Primary(instanceLock);
        }

        // The client awaits pipe I/O; running it on the thread pool keeps the caller's
        // synchronization context (the WPF dispatcher) out of the way.
        var activation = Task.Run(() => InstanceActivationClient.RequestActivationAsync(identity.PipeName, activationTimeout, allowSetForeground))
            .GetAwaiter()
            .GetResult();
        if (activation == InstanceActivationResult.Activated)
        {
            return SingleInstanceStartupResult.Secondary(SingleInstanceRole.ActivatedExisting);
        }

        // The other instance may have exited meanwhile (it was closing, or was closed in Task
        // Manager after it stopped responding). Then this process takes over.
        try
        {
            instanceLock = SingleInstanceLock.TryAcquire(identity.MutexName);
        }
        catch (Exception exception) when (IsLockFailure(exception))
        {
            instanceLock = null;
        }

        if (instanceLock is not null)
        {
            return SingleInstanceStartupResult.Primary(instanceLock);
        }

        return SingleInstanceStartupResult.Secondary(activation == InstanceActivationResult.NotResponding
            ? SingleInstanceRole.ExistingNotResponding
            : SingleInstanceRole.ExistingActivationFailed);
    }

    private static bool IsLockFailure(Exception exception)
    {
        return exception is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException or ArgumentException;
    }
}
