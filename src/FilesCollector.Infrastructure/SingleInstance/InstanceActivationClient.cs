using System.IO.Pipes;

namespace FilesCollector.Infrastructure.SingleInstance;

public enum InstanceActivationResult
{
    /// <summary>The running instance showed its window.</summary>
    Activated,

    /// <summary>The running instance did not answer in time (busy, frozen, starting or closing).</summary>
    NotResponding,

    /// <summary>The running instance answered but could not show its window, or the answer was invalid.</summary>
    Failed
}

/// <summary>
/// Asks the running instance to show its main window.
/// </summary>
public static class InstanceActivationClient
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(50);

    /// <param name="pipeName">The pipe of the running instance (<see cref="SingleInstanceIdentity.PipeName"/>).</param>
    /// <param name="timeout">Time for the whole conversation, from connecting to the answer.</param>
    /// <param name="allowSetForeground">
    /// Called with the server's process id before the request is sent. On Windows it should call
    /// <c>AllowSetForegroundWindow</c>: the new process may take the foreground, the running one
    /// may not unless the new one passes the right on.
    /// </param>
    public static async Task<InstanceActivationResult> RequestActivationAsync(
        string pipeName,
        TimeSpan timeout,
        Action<int>? allowSetForeground = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        var token = timeoutSource.Token;

        try
        {
            while (true)
            {
                var result = await TryRequestOnceAsync(pipeName, allowSetForeground, token).ConfigureAwait(false);
                if (result is not null)
                {
                    return result.Value;
                }

                // The connection broke before the greeting, so the server has done nothing yet
                // and the request can be repeated. This happens when another client is being
                // served (on Unix the new connection waits in the queue of the pipe that is about
                // to close) or when the server is re-creating its pipe.
                await Task.Delay(RetryDelay, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return InstanceActivationResult.NotResponding;
        }
        catch (Exception exception) when (exception is IOException or TimeoutException)
        {
            // The pipe broke after the request was sent: the running instance is closing.
            return InstanceActivationResult.NotResponding;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or InvalidDataException)
        {
            // The pipe belongs to another user, or the answer is not a valid message.
            return InstanceActivationResult.Failed;
        }
    }

    /// <returns>The result, or <see langword="null"/> when the connection broke before the greeting.</returns>
    private static async Task<InstanceActivationResult?> TryRequestOnceAsync(string pipeName, Action<int>? allowSetForeground, CancellationToken token)
    {
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await using (pipe.ConfigureAwait(false))
        {
            string? greeting;
            try
            {
                // Waits until the pipe appears: the running instance may still be starting.
                await pipe.ConnectAsync(token).ConfigureAwait(false);
                greeting = await InstanceActivationProtocol.ReadLineAsync(pipe, token).ConfigureAwait(false);
            }
            catch (IOException)
            {
                return null;
            }

            if (greeting is null)
            {
                return null;
            }

            if (!InstanceActivationProtocol.TryParseGreeting(greeting, out var serverProcessId))
            {
                return InstanceActivationResult.Failed;
            }

            allowSetForeground?.Invoke(serverProcessId);
            await InstanceActivationProtocol.WriteLineAsync(pipe, InstanceActivationProtocol.ActivateCommand, token).ConfigureAwait(false);

            var reply = await InstanceActivationProtocol.ReadLineAsync(pipe, token).ConfigureAwait(false);
            return reply == InstanceActivationProtocol.SuccessReply
                ? InstanceActivationResult.Activated
                : InstanceActivationResult.Failed;
        }
    }
}
