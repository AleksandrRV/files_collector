using System.IO.Pipes;
using Microsoft.Extensions.Logging;

namespace FilesCollector.Infrastructure.SingleInstance;

/// <summary>
/// Listens for requests from new instances to show the main window of this one.
/// </summary>
/// <remarks>
/// Clients are served one at a time on a background task. The activation callback usually
/// switches to the UI thread; if that thread does not respond, the client times out and
/// reports that the running instance is not responding.
/// </remarks>
public sealed class InstanceActivationServer : IDisposable
{
    public static readonly TimeSpan DefaultClientTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan PipeCreationRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);

    private readonly string _pipeName;
    private readonly Func<CancellationToken, Task> _activate;
    private readonly ILogger _logger;
    private readonly TimeSpan _clientTimeout;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _listening;
    private int _disposed;

    private InstanceActivationServer(string pipeName, Func<CancellationToken, Task> activate, ILogger logger, TimeSpan clientTimeout)
    {
        _pipeName = pipeName;
        _activate = activate;
        _logger = logger;
        _clientTimeout = clientTimeout;
        _listening = Task.Run(() => ListenAsync(_stopping.Token));
    }

    /// <param name="pipeName">The pipe to listen on (<see cref="SingleInstanceIdentity.PipeName"/>).</param>
    /// <param name="activate">
    /// Shows the main window. It is called on a thread-pool thread; the token is cancelled when
    /// the request times out or the server stops. A thrown exception is reported to the client.
    /// </param>
    /// <param name="logger">Receives requests and problems.</param>
    /// <param name="clientTimeout">Time for serving one client; <see cref="DefaultClientTimeout"/> when omitted.</param>
    public static InstanceActivationServer Start(string pipeName, Func<CancellationToken, Task> activate, ILogger logger, TimeSpan? clientTimeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentNullException.ThrowIfNull(activate);
        ArgumentNullException.ThrowIfNull(logger);
        var timeout = clientTimeout ?? DefaultClientTimeout;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);

        return new InstanceActivationServer(pipeName, activate, logger, timeout);
    }

    /// <summary>
    /// Stops listening. A request that is being served is cancelled.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stopping.Cancel();
        try
        {
            _listening.Wait(StopTimeout);
        }
        catch (AggregateException)
        {
            // ListenAsync logs its own failures; nothing is left to report here.
        }

        if (_listening.IsCompleted)
        {
            _stopping.Dispose();
        }
    }

    private async Task ListenAsync(CancellationToken stoppingToken)
    {
        var creationFailureLogged = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                // One instance of the pipe: a second server with the same name cannot be created.
                pipe = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (!creationFailureLogged)
                {
                    _logger.LogWarning(exception, "The activation pipe could not be created; other instances cannot show this window. Retrying.");
                    creationFailureLogged = true;
                }

                if (!await DelayAsync(PipeCreationRetryDelay, stoppingToken).ConfigureAwait(false))
                {
                    return;
                }

                continue;
            }

            creationFailureLogged = false;
            await using (pipe.ConfigureAwait(false))
            {
                try
                {
                    await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (IOException exception)
                {
                    // The client gave up while the connection was being established.
                    _logger.LogInformation(exception, "An activation client disconnected before it was served.");
                    continue;
                }

                await ServeClientAsync(pipe, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private async Task ServeClientAsync(Stream pipe, CancellationToken stoppingToken)
    {
        using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        requestTimeout.CancelAfter(_clientTimeout);
        var token = requestTimeout.Token;

        try
        {
            await InstanceActivationProtocol.WriteLineAsync(pipe, InstanceActivationProtocol.CreateGreeting(Environment.ProcessId), token).ConfigureAwait(false);
            var command = await InstanceActivationProtocol.ReadLineAsync(pipe, token).ConfigureAwait(false);
            if (command is null)
            {
                return;
            }

            if (command != InstanceActivationProtocol.ActivateCommand)
            {
                _logger.LogWarning("An activation client sent an unknown command; it was ignored.");
                return;
            }

            _logger.LogInformation("Another instance was started; showing the main window.");
            var reply = await ActivateAsync(token).ConfigureAwait(false);
            await InstanceActivationProtocol.WriteLineAsync(pipe, reply, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The server is stopping.
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("An activation request was not completed within {Timeout}.", _clientTimeout);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ObjectDisposedException)
        {
            _logger.LogWarning(exception, "An activation request failed.");
        }
    }

    private async Task<string> ActivateAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _activate(cancellationToken).ConfigureAwait(false);
            return InstanceActivationProtocol.SuccessReply;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // The callback runs arbitrary UI code; any failure is reported to the client and the server keeps listening.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _logger.LogError(exception, "The main window could not be shown at the request of another instance.");
            return InstanceActivationProtocol.FailureReply;
        }
    }

    private static async Task<bool> DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
