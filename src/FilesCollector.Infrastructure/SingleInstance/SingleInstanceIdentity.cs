using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using FilesCollector.Core.FileSystem;

namespace FilesCollector.Infrastructure.SingleInstance;

/// <summary>
/// Names of the operating-system objects that tie one data directory to one running instance.
/// </summary>
/// <remarks>
/// The names are derived from the data directory, so the scope follows <see cref="AppPaths"/>:
/// in the normal mode the directory is per user, which gives one instance per user; in the
/// portable mode it lives next to the executable, which gives one instance per copy.
/// </remarks>
public sealed class SingleInstanceIdentity
{
    private const string NamePrefix = "FilesCollector-";

    private SingleInstanceIdentity(string mutexName, string pipeName)
    {
        MutexName = mutexName;
        PipeName = pipeName;
    }

    /// <summary>Name of the mutex that marks the instance owning the data directory.</summary>
    public string MutexName { get; }

    /// <summary>Name of the pipe through which other instances ask the owner to show its window.</summary>
    public string PipeName { get; }

    public static SingleInstanceIdentity ForDataDirectory(string localDataDirectory)
    {
        using var process = Process.GetCurrentProcess();
        return ForDataDirectory(localDataDirectory, process.SessionId);
    }

    /// <param name="localDataDirectory">The application data directory (<see cref="AppPaths.LocalDataDirectory"/>).</param>
    /// <param name="sessionId">
    /// The logon session. Pipe names are machine-wide on Windows, unlike the session-scoped
    /// mutex, so the session is part of the pipe name.
    /// </param>
    public static SingleInstanceIdentity ForDataDirectory(string localDataDirectory, int sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localDataDirectory);
        ArgumentOutOfRangeException.ThrowIfNegative(sessionId);

        // Windows paths are case-insensitive: "C:\Data" and "c:\data\" are the same directory.
        var key = FilePaths.Normalize(localDataDirectory).ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)), 0, 16);
        var baseName = NamePrefix + hash;
        return new SingleInstanceIdentity(baseName, baseName + "-" + sessionId.ToString(CultureInfo.InvariantCulture));
    }
}
