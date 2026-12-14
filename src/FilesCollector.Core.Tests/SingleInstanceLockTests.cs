using FilesCollector.Infrastructure.SingleInstance;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

public sealed class SingleInstanceIdentityTests
{
    [Fact]
    public void Same_directory_written_differently_gives_the_same_names()
    {
        var directory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "Data");

        var first = SingleInstanceIdentity.ForDataDirectory(directory, 1);
        var withTrailingSeparator = SingleInstanceIdentity.ForDataDirectory(directory + Path.DirectorySeparatorChar, 1);
        var withOtherCase = SingleInstanceIdentity.ForDataDirectory(directory.ToUpperInvariant(), 1);
        var withDotSegment = SingleInstanceIdentity.ForDataDirectory(Path.Combine(directory, "sub", ".."), 1);

        withTrailingSeparator.MutexName.Should().Be(first.MutexName);
        withOtherCase.MutexName.Should().Be(first.MutexName);
        withDotSegment.MutexName.Should().Be(first.MutexName);
        withDotSegment.PipeName.Should().Be(first.PipeName);
    }

    [Fact]
    public void Different_directories_give_different_names()
    {
        var root = Path.Combine(Path.GetTempPath(), "FilesCollectorTests");

        var first = SingleInstanceIdentity.ForDataDirectory(Path.Combine(root, "copy-1", "app-data"), 1);
        var second = SingleInstanceIdentity.ForDataDirectory(Path.Combine(root, "copy-2", "app-data"), 1);

        second.MutexName.Should().NotBe(first.MutexName);
        second.PipeName.Should().NotBe(first.PipeName);
    }

    [Fact]
    public void Pipe_name_depends_on_the_session_and_the_mutex_name_does_not()
    {
        var directory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "Data");

        var session1 = SingleInstanceIdentity.ForDataDirectory(directory, 1);
        var session2 = SingleInstanceIdentity.ForDataDirectory(directory, 2);

        // The mutex is session-scoped by the operating system; pipe names are machine-wide.
        session2.MutexName.Should().Be(session1.MutexName);
        session2.PipeName.Should().NotBe(session1.PipeName);
    }

    [Fact]
    public void Names_are_short_and_contain_only_safe_characters()
    {
        var longDirectory = Path.Combine(Path.GetTempPath(), new string('x', 200), "Папка данных");

        var identity = SingleInstanceIdentity.ForDataDirectory(longDirectory, int.MaxValue);

        identity.MutexName.Should().MatchRegex("^FilesCollector-[0-9A-F]{32}$");
        identity.PipeName.Should().MatchRegex("^FilesCollector-[0-9A-F]{32}-[0-9]+$");
        identity.PipeName.Length.Should().BeLessThan(64, "on Unix the pipe is a socket file with a short path limit");
    }

    [Fact]
    public void Current_session_overload_uses_the_process_session()
    {
        var directory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "Data");
        using var process = System.Diagnostics.Process.GetCurrentProcess();

        SingleInstanceIdentity.ForDataDirectory(directory).PipeName
            .Should().Be(SingleInstanceIdentity.ForDataDirectory(directory, process.SessionId).PipeName);
    }
}

public sealed class SingleInstanceLockTests
{
    [Fact]
    public void Only_one_owner_at_a_time()
    {
        var name = UniqueName();

        using var first = SingleInstanceLock.TryAcquire(name);
        using var other = LockHolder.Start(name);

        first.Should().NotBeNull();
        first!.PreviousOwnerTerminated.Should().BeFalse();
        other.Acquired.Should().BeFalse();
    }

    [Fact]
    public void Disposing_releases_the_lock_for_the_next_instance()
    {
        var name = UniqueName();
        var first = SingleInstanceLock.TryAcquire(name);
        first.Should().NotBeNull();

        first!.Dispose();
        first.Dispose();
        using var next = LockHolder.Start(name);

        next.Acquired.Should().BeTrue();
        next.PreviousOwnerTerminated.Should().BeFalse();
    }

    [Fact]
    public void Lock_of_an_owner_that_ended_without_releasing_is_taken_over()
    {
        var name = UniqueName();
        SingleInstanceLock? abandoned = null;
        var owner = new Thread(() => abandoned = SingleInstanceLock.TryAcquire(name));
        owner.Start();
        owner.Join();
        abandoned.Should().NotBeNull();

        using var next = SingleInstanceLock.TryAcquire(name);

        next.Should().NotBeNull();
        next!.PreviousOwnerTerminated.Should().BeTrue();

        // Disposing on a thread that does not own the mutex must not throw. A fresh thread is
        // used: this test thread owns the mutex now through the second handle.
        Exception? disposeError = null;
        var disposer = new Thread(() =>
        {
            try
            {
                abandoned!.Dispose();
            }
            catch (Exception exception)
            {
                disposeError = exception;
            }
        });
        disposer.Start();
        disposer.Join();
        disposeError.Should().BeNull();
    }

    [Fact]
    public void Different_names_do_not_block_each_other()
    {
        using var first = SingleInstanceLock.TryAcquire(UniqueName());
        using var other = LockHolder.Start(UniqueName());

        first.Should().NotBeNull();
        other.Acquired.Should().BeTrue();
    }

    internal static string UniqueName()
    {
        return "FilesCollectorTests-" + Guid.NewGuid().ToString("N");
    }
}

/// <summary>
/// Holds a <see cref="SingleInstanceLock"/> on a dedicated thread, the way another instance would.
/// </summary>
internal sealed class LockHolder : IDisposable
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    private readonly ManualResetEventSlim _ready = new();
    private readonly ManualResetEventSlim _release = new();
    private readonly Thread _thread;

    private LockHolder(string mutexName)
    {
        _thread = new Thread(() =>
        {
            using var instanceLock = SingleInstanceLock.TryAcquire(mutexName);
            Acquired = instanceLock is not null;
            PreviousOwnerTerminated = instanceLock?.PreviousOwnerTerminated ?? false;
            _ready.Set();
            _release.Wait(WaitLimit);
        })
        {
            IsBackground = true,
            Name = "Other instance"
        };
    }

    public bool Acquired { get; private set; }

    public bool PreviousOwnerTerminated { get; private set; }

    public static LockHolder Start(string mutexName)
    {
        var holder = new LockHolder(mutexName);
        holder._thread.Start();
        holder._ready.Wait(WaitLimit).Should().BeTrue();
        return holder;
    }

    /// <summary>Releases the lock after <paramref name="delay"/> without blocking the caller.</summary>
    public void ReleaseAfter(TimeSpan delay)
    {
        _ = Task.Delay(delay).ContinueWith(
            _ =>
            {
                try
                {
                    _release.Set();
                }
                catch (ObjectDisposedException)
                {
                    // The holder was disposed (and released) earlier.
                }
            },
            TaskScheduler.Default);
    }

    public void Dispose()
    {
        _release.Set();
        _thread.Join(WaitLimit);
        _ready.Dispose();
        _release.Dispose();
    }
}
