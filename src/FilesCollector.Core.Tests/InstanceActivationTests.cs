using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using FilesCollector.Infrastructure.SingleInstance;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FilesCollector.Core.Tests;

public sealed class InstanceActivationTests
{
    private static readonly TimeSpan GenerousTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(500);

    [Fact]
    public async Task Request_shows_the_window_of_the_running_instance()
    {
        var pipeName = UniquePipeName();
        var activations = 0;
        using var server = InstanceActivationServer.Start(pipeName, _ => { Interlocked.Increment(ref activations); return Task.CompletedTask; }, new RecordingLogger());

        var result = await InstanceActivationClient.RequestActivationAsync(pipeName, GenerousTimeout);

        result.Should().Be(InstanceActivationResult.Activated);
        activations.Should().Be(1);
    }

    [Fact]
    public async Task Client_passes_the_foreground_right_to_the_server_process_before_asking()
    {
        var pipeName = UniquePipeName();
        var events = new ConcurrentQueue<string>();
        using var server = InstanceActivationServer.Start(pipeName, _ => { events.Enqueue("activate"); return Task.CompletedTask; }, new RecordingLogger());

        var result = await InstanceActivationClient.RequestActivationAsync(pipeName, GenerousTimeout, processId => events.Enqueue($"allow {processId}"));

        result.Should().Be(InstanceActivationResult.Activated);
        events.Should().Equal($"allow {Environment.ProcessId}", "activate");
    }

    [Fact]
    public async Task Server_answers_several_instances_one_after_another()
    {
        var pipeName = UniquePipeName();
        var activations = 0;
        using var server = InstanceActivationServer.Start(pipeName, _ => { Interlocked.Increment(ref activations); return Task.CompletedTask; }, new RecordingLogger());

        for (var attempt = 0; attempt < 3; attempt++)
        {
            (await InstanceActivationClient.RequestActivationAsync(pipeName, GenerousTimeout)).Should().Be(InstanceActivationResult.Activated);
        }

        var parallel = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => InstanceActivationClient.RequestActivationAsync(pipeName, GenerousTimeout)));

        parallel.Should().OnlyContain(result => result == InstanceActivationResult.Activated);
        activations.Should().Be(6);
    }

    [Fact]
    public async Task No_running_server_means_not_responding_within_the_timeout()
    {
        var stopwatch = Stopwatch.StartNew();

        var result = await InstanceActivationClient.RequestActivationAsync(UniquePipeName(), ShortTimeout);

        result.Should().Be(InstanceActivationResult.NotResponding);
        stopwatch.Elapsed.Should().BeLessThan(TimeBudget.Of(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Frozen_window_means_not_responding_and_the_server_recovers()
    {
        var pipeName = UniquePipeName();
        var calls = 0;
        var logger = new RecordingLogger();
        using var server = InstanceActivationServer.Start(
            pipeName,
            async token =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    // The first request hangs like a busy UI thread until the server gives up.
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
            },
            logger,
            clientTimeout: TimeSpan.FromSeconds(1));

        var frozen = await InstanceActivationClient.RequestActivationAsync(pipeName, ShortTimeout);
        var recovered = await InstanceActivationClient.RequestActivationAsync(pipeName, GenerousTimeout);

        frozen.Should().Be(InstanceActivationResult.NotResponding);
        recovered.Should().Be(InstanceActivationResult.Activated);
        logger.Messages.Should().Contain(message => message.Contains("not completed within", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Failure_to_show_the_window_is_reported_and_the_server_keeps_listening()
    {
        var pipeName = UniquePipeName();
        var calls = 0;
        var logger = new RecordingLogger();
        using var server = InstanceActivationServer.Start(
            pipeName,
            _ => Interlocked.Increment(ref calls) == 1
                ? throw new InvalidOperationException("The window is closing.")
                : Task.CompletedTask,
            logger);

        var failed = await InstanceActivationClient.RequestActivationAsync(pipeName, GenerousTimeout);
        var next = await InstanceActivationClient.RequestActivationAsync(pipeName, GenerousTimeout);

        failed.Should().Be(InstanceActivationResult.Failed);
        next.Should().Be(InstanceActivationResult.Activated);
        logger.Errors.Should().ContainSingle().Which.Should().BeOfType<InvalidOperationException>();
    }

    [Fact]
    public async Task Unknown_or_oversized_messages_are_ignored()
    {
        var pipeName = UniquePipeName();
        var activations = 0;
        var logger = new RecordingLogger();
        using var server = InstanceActivationServer.Start(pipeName, _ => { Interlocked.Increment(ref activations); return Task.CompletedTask; }, logger);

        await SendRawAsync(pipeName, "HELLO\n");
        await SendRawAsync(pipeName, new string('A', 1000));
        await SendRawAsync(pipeName, string.Empty);
        var result = await InstanceActivationClient.RequestActivationAsync(pipeName, GenerousTimeout);

        result.Should().Be(InstanceActivationResult.Activated);
        activations.Should().Be(1);
        logger.Messages.Should().Contain(message => message.Contains("unknown command", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Invalid_greeting_from_a_foreign_server_is_a_failure()
    {
        var pipeName = UniquePipeName();
        var foreign = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await using (foreign)
        {
            var serving = Task.Run(async () =>
            {
                await foreign.WaitForConnectionAsync();
                await foreign.WriteAsync(Encoding.ASCII.GetBytes("SOMETHING ELSE\n"));
            });

            var result = await InstanceActivationClient.RequestActivationAsync(pipeName, GenerousTimeout);
            await serving;

            result.Should().Be(InstanceActivationResult.Failed);
        }
    }

    [Fact]
    public async Task Stopped_server_no_longer_answers()
    {
        var pipeName = UniquePipeName();
        var server = InstanceActivationServer.Start(pipeName, _ => Task.CompletedTask, new RecordingLogger());
        (await InstanceActivationClient.RequestActivationAsync(pipeName, GenerousTimeout)).Should().Be(InstanceActivationResult.Activated);

        var stopwatch = Stopwatch.StartNew();
        server.Dispose();
        server.Dispose();
        stopwatch.Elapsed.Should().BeLessThan(TimeBudget.Of(TimeSpan.FromSeconds(3)));

        (await InstanceActivationClient.RequestActivationAsync(pipeName, ShortTimeout)).Should().Be(InstanceActivationResult.NotResponding);
    }

    [Fact]
    public async Task Stopping_cancels_a_request_that_is_being_served()
    {
        var pipeName = UniquePipeName();
        using var started = new SemaphoreSlim(0);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = InstanceActivationServer.Start(
            pipeName,
            async token =>
            {
                started.Release();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
                catch (OperationCanceledException)
                {
                    cancelled.SetResult();
                    throw;
                }
            },
            new RecordingLogger());

        var request = InstanceActivationClient.RequestActivationAsync(pipeName, GenerousTimeout);
        (await started.WaitAsync(GenerousTimeout)).Should().BeTrue();
        server.Dispose();

        (await Task.WhenAny(cancelled.Task, Task.Delay(GenerousTimeout))).Should().Be(cancelled.Task);
        (await request).Should().NotBe(InstanceActivationResult.Activated);
    }

    [Fact]
    public void Startup_without_another_instance_makes_this_process_primary()
    {
        var identity = UniqueIdentity();

        var result = SingleInstanceStartup.Run(identity, ShortTimeout);
        using var instanceLock = result.Lock;

        result.Role.Should().Be(SingleInstanceRole.Primary);
        result.Lock.Should().NotBeNull();
        result.LockError.Should().BeNull();
        using var other = LockHolder.Start(identity.MutexName);
        other.Acquired.Should().BeFalse();
    }

    [Fact]
    public void Startup_next_to_a_responsive_instance_activates_it()
    {
        var identity = UniqueIdentity();
        var activations = 0;
        int? allowedProcess = null;
        using var other = LockHolder.Start(identity.MutexName);
        using var server = InstanceActivationServer.Start(identity.PipeName, _ => { Interlocked.Increment(ref activations); return Task.CompletedTask; }, new RecordingLogger());

        var result = SingleInstanceStartup.Run(identity, GenerousTimeout, processId => allowedProcess = processId);

        result.Role.Should().Be(SingleInstanceRole.ActivatedExisting);
        result.Lock.Should().BeNull();
        activations.Should().Be(1);
        allowedProcess.Should().Be(Environment.ProcessId);
    }

    [Fact]
    public void Startup_next_to_a_frozen_instance_reports_it()
    {
        var identity = UniqueIdentity();
        using var other = LockHolder.Start(identity.MutexName);

        var result = SingleInstanceStartup.Run(identity, ShortTimeout);

        result.Role.Should().Be(SingleInstanceRole.ExistingNotResponding);
        result.Lock.Should().BeNull();
    }

    [Fact]
    public void Startup_reports_an_instance_that_could_not_show_its_window()
    {
        var identity = UniqueIdentity();
        using var other = LockHolder.Start(identity.MutexName);
        using var server = InstanceActivationServer.Start(identity.PipeName, _ => throw new InvalidOperationException("No window."), new RecordingLogger());

        var result = SingleInstanceStartup.Run(identity, GenerousTimeout);

        result.Role.Should().Be(SingleInstanceRole.ExistingActivationFailed);
    }

    [Fact]
    public void Startup_takes_over_when_the_other_instance_exits_meanwhile()
    {
        var identity = UniqueIdentity();
        using var other = LockHolder.Start(identity.MutexName);
        other.ReleaseAfter(TimeSpan.FromMilliseconds(200));

        // The other instance has no pipe (it is closing) and releases the lock before the timeout.
        var result = SingleInstanceStartup.Run(identity, TimeSpan.FromSeconds(1.5));
        using var instanceLock = result.Lock;

        result.Role.Should().Be(SingleInstanceRole.Primary);
        result.Lock.Should().NotBeNull();
    }

    private static string UniquePipeName()
    {
        return "FilesCollectorTests-" + Guid.NewGuid().ToString("N")[..24];
    }

    private static SingleInstanceIdentity UniqueIdentity()
    {
        return SingleInstanceIdentity.ForDataDirectory(Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N")));
    }

    private static async Task SendRawAsync(string pipeName, string text)
    {
        // On Unix, where a pipe is a socket, a connection made while the server replaces its
        // listening socket between two conversations is reset before the greeting; Windows
        // pipes queue it. Such a connection is made again.
        for (var attempt = 1; ; attempt++)
        {
            var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await client.ConnectAsync((int)GenerousTimeout.TotalMilliseconds);
                using var reader = new StreamReader(client, Encoding.ASCII, leaveOpen: true);
                string? greeting;
                try
                {
                    greeting = await reader.ReadLineAsync();
                }
                catch (Exception exception) when (IsConnectionClosed(exception) && attempt < 3)
                {
                    continue;
                }

                greeting.Should().StartWith("FILES-COLLECTOR-ACTIVATION 1 ");
                await SendCommandAsync(client, text);
                return;
            }
            finally
            {
                try
                {
                    await client.DisposeAsync();
                }
                catch (Exception exception) when (IsConnectionClosed(exception))
                {
                    // Closing a socket the server has reset reports the reset again.
                }
            }
        }
    }

    private static async Task SendCommandAsync(NamedPipeClientStream client, string text)
    {
        if (text.Length == 0)
        {
            // Hang up without a command.
            return;
        }

        try
        {
            await client.WriteAsync(Encoding.ASCII.GetBytes(text));
            await client.FlushAsync();
        }
        catch (Exception exception) when (IsConnectionClosed(exception))
        {
            // The server may close the pipe before the whole oversized message is written.
        }

        // Wait until the server closes the conversation.
        using var timeout = new CancellationTokenSource(GenerousTimeout);
        var buffer = new byte[16];
        try
        {
            while (await client.ReadAsync(buffer, timeout.Token) > 0)
            {
            }
        }
        catch (Exception exception) when (IsConnectionClosed(exception))
        {
            // A close with unread data arrives as a reset instead of the end of the stream.
        }
    }

    /// <summary>
    /// Pipe errors that mean the server hung up. Windows reports them as
    /// <see cref="IOException"/>; on Unix, where the pipe is a socket, a reset can surface
    /// as <see cref="SocketException"/>.
    /// </summary>
    private static bool IsConnectionClosed(Exception exception)
    {
        return exception is IOException or SocketException;
    }
}

/// <summary>
/// Collects log records for assertions.
/// </summary>
internal sealed class RecordingLogger : ILogger
{
    private readonly ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> _records = new();

    public IEnumerable<string> Messages => _records.Select(record => record.Message);

    public IEnumerable<Exception> Errors => _records.Where(record => record.Level >= LogLevel.Error && record.Exception is not null).Select(record => record.Exception!);

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull
    {
        return null;
    }

    public bool IsEnabled(LogLevel logLevel)
    {
        return true;
    }

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        _records.Enqueue((logLevel, formatter(state, exception), exception));
    }
}
