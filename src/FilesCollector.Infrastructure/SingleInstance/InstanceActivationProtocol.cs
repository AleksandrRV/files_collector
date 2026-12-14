using System.Globalization;

namespace FilesCollector.Infrastructure.SingleInstance;

/// <summary>
/// The conversation between a new instance (client) and the running one (server) over the pipe.
/// </summary>
/// <remarks>
/// Every message is one ASCII line ending with '\n':
/// <code>
/// server: FILES-COLLECTOR-ACTIVATION 1 &lt;server process id&gt;
/// client: ACTIVATE
/// server: OK | FAILED
/// </code>
/// The process id lets the client allow the server to take the foreground before it asks
/// for activation (Windows otherwise only flashes the taskbar button).
/// </remarks>
internal static class InstanceActivationProtocol
{
    public const string GreetingPrefix = "FILES-COLLECTOR-ACTIVATION 1 ";
    public const string ActivateCommand = "ACTIVATE";
    public const string SuccessReply = "OK";
    public const string FailureReply = "FAILED";
    public const int MaxLineLength = 128;

    public static string CreateGreeting(int processId)
    {
        return GreetingPrefix + processId.ToString(CultureInfo.InvariantCulture);
    }

    public static bool TryParseGreeting(string? line, out int processId)
    {
        processId = 0;
        return line is not null
            && line.StartsWith(GreetingPrefix, StringComparison.Ordinal)
            && int.TryParse(line.AsSpan(GreetingPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out processId)
            && processId > 0;
    }

    public static async Task WriteLineAsync(Stream stream, string line, CancellationToken cancellationToken)
    {
        var bytes = Encoding.ASCII.GetBytes(line + "\n");
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <returns>The line without '\n', or <see langword="null"/> when the other side closed the pipe.</returns>
    /// <exception cref="InvalidDataException">The line is longer than <see cref="MaxLineLength"/>.</exception>
    public static async Task<string?> ReadLineAsync(Stream stream, CancellationToken cancellationToken)
    {
        // Messages are a few bytes long, so reading byte by byte keeps the parser trivial and
        // never consumes bytes that belong to the next message.
        var buffer = new byte[MaxLineLength];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length, 1), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            if (buffer[length] == (byte)'\n')
            {
                return Encoding.ASCII.GetString(buffer, 0, length);
            }

            length++;
        }

        throw new InvalidDataException("The activation message is too long.");
    }
}
