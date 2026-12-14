using System.Globalization;
using Microsoft.Extensions.Logging;

namespace FilesCollector.Infrastructure;

/// <summary>
/// Writes the application log to <c>files-collector-YYYY-MM-DD.log</c>.
/// </summary>
/// <remarks>
/// <para>
/// The file is shared for reading and deleting, so it can be viewed or removed while the
/// program runs. A second writer is refused: records of two processes in one file could
/// overwrite each other.
/// </para>
/// <para>
/// Logging never prevents the program from working. When the daily file cannot be opened
/// (another process holds it), the provider writes to <c>files-collector-YYYY-MM-DD-PID.log</c>;
/// when the logs directory is unusable, to the same name in the fallback directory (by default
/// <c>%TEMP%\FilesCollector\logs</c>); when nothing can be opened, records are dropped. The
/// reason for a fallback is the first record of the file. A write error later in the session
/// (for example, a full disk) stops file logging instead of throwing.
/// </para>
/// </remarks>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private const int RetainedFileCount = 14;
    private const string FileSearchPattern = "files-collector-*.log";
    private static readonly string CategoryName = typeof(FileLoggerProvider).FullName!;

    private readonly object _syncRoot = new();
    private StreamWriter? _writer;
    private bool _disposed;

    public FileLoggerProvider(string logsDirectory, DateTimeOffset startedAt)
        : this(logsDirectory, startedAt, Environment.ProcessId, DefaultFallbackDirectory)
    {
    }

    /// <param name="logsDirectory">The preferred directory (<see cref="AppPaths.LogsDirectory"/>).</param>
    /// <param name="startedAt">Determines the date in the file name.</param>
    /// <param name="processId">Used in the name of a fallback file.</param>
    /// <param name="fallbackDirectory">Used when <paramref name="logsDirectory"/> is unusable; <see langword="null"/> for none.</param>
    public FileLoggerProvider(string logsDirectory, DateTimeOffset startedAt, int processId, string? fallbackDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logsDirectory);

        var date = startedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var processFileName = string.Create(CultureInfo.InvariantCulture, $"files-collector-{date}-{processId}.log");
        var candidates = new List<string>(3);
        var problems = new List<string>();

        if (TryPrepareDirectory(logsDirectory, problems))
        {
            candidates.Add(Path.Combine(logsDirectory, $"files-collector-{date}.log"));
            candidates.Add(Path.Combine(logsDirectory, processFileName));
        }

        if (!string.IsNullOrWhiteSpace(fallbackDirectory) && TryPrepareDirectory(fallbackDirectory, problems))
        {
            candidates.Add(Path.Combine(fallbackDirectory, processFileName));
        }

        foreach (var candidate in candidates)
        {
            if (TryOpen(candidate, problems, out var writer))
            {
                _writer = writer;
                LogFilePath = candidate;
                break;
            }
        }

        foreach (var problem in problems)
        {
            Write(LogLevel.Warning, CategoryName, default, null, problem);
        }
    }

    /// <summary>
    /// <c>%TEMP%\FilesCollector\logs</c>: used when the logs directory of the program is unusable.
    /// </summary>
    public static string DefaultFallbackDirectory => Path.Combine(Path.GetTempPath(), "FilesCollector", "logs");

    /// <summary>
    /// The file being written, or <see langword="null"/> when no log file could be opened.
    /// </summary>
    public string? LogFilePath { get; }

    private bool IsWriting
    {
        get
        {
            lock (_syncRoot)
            {
                return !_disposed && _writer is not null;
            }
        }
    }

    public ILogger CreateLogger(string categoryName)
    {
        // No exception after disposal: a late logger (for example during shutdown) just drops records.
        return new FileLogger(this, categoryName);
    }

    public void Dispose()
    {
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CloseWriter();
        }
    }

    private void Write(LogLevel logLevel, string categoryName, EventId eventId, Exception? exception, string message)
    {
        var record = string.Create(CultureInfo.InvariantCulture, $"{DateTimeOffset.Now:O}\t{logLevel}\t{categoryName}\t{eventId.Id}\t{message}");
        if (exception is not null)
        {
            record += Environment.NewLine + exception;
        }

        lock (_syncRoot)
        {
            if (_disposed || _writer is null)
            {
                return;
            }

            try
            {
                _writer.WriteLine(record);
            }
            catch (Exception writeException) when (writeException is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                // For example, the disk is full or the removable drive was ejected. The program
                // keeps working; file logging stops for the rest of the session.
                CloseWriter();
            }
        }
    }

    private void CloseWriter()
    {
        var writer = _writer;
        _writer = null;
        if (writer is null)
        {
            return;
        }

        try
        {
            writer.Dispose();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // The data that could not be flushed is lost either way.
        }
    }

    private static bool TryPrepareDirectory(string directory, List<string> problems)
    {
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception exception) when (IsFileSystemError(exception))
        {
            problems.Add($"The log directory '{directory}' is unusable: {exception.Message}");
            return false;
        }

        DeleteExpiredFiles(directory);
        return true;
    }

    private static void DeleteExpiredFiles(string directory)
    {
        string[] expiredFiles;
        try
        {
            expiredFiles = Directory.EnumerateFiles(directory, FileSearchPattern)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Skip(RetainedFileCount)
                .ToArray();
        }
        catch (Exception exception) when (IsFileSystemError(exception))
        {
            return;
        }

        foreach (var expiredFile in expiredFiles)
        {
            try
            {
                File.Delete(expiredFile);
            }
            catch (Exception exception) when (IsFileSystemError(exception))
            {
                // A log held open by another process is deleted on a later start.
            }
        }
    }

    private static bool TryOpen(string path, List<string> problems, out StreamWriter? writer)
    {
        try
        {
            var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete);
            writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true
            };
            return true;
        }
        catch (Exception exception) when (IsFileSystemError(exception))
        {
            problems.Add($"The log file '{path}' could not be opened: {exception.Message}");
            writer = null;
            return false;
        }
    }

    private static bool IsFileSystemError(Exception exception)
    {
        return exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException;
    }

    private sealed class FileLogger : ILogger
    {
        private readonly FileLoggerProvider _provider;
        private readonly string _categoryName;

        public FileLogger(FileLoggerProvider provider, string categoryName)
        {
            _provider = provider;
            _categoryName = categoryName;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return logLevel >= LogLevel.Information && logLevel != LogLevel.None && _provider.IsWriting;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (!IsEnabled(logLevel))
            {
                return;
            }

            _provider.Write(logLevel, _categoryName, eventId, exception, formatter(state, exception));
        }
    }
}
