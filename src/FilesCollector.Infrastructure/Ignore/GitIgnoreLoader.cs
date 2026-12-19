using System.Security.Cryptography;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Presets;
using Microsoft.Extensions.Logging;

namespace FilesCollector.Infrastructure.Ignore;

/// <summary>
/// Finds and reads the ignore files of a scan root (see <see cref="GitIgnoreMode"/>).
/// </summary>
/// <remarks>
/// <para>Automatic mode, as Git does it:</para>
/// <list type="bullet">
/// <item>the Git repository is the nearest folder at or above the root with a ".git"
/// folder or file (a worktree or submodule: its "gitdir:" and "commondir" are followed);</item>
/// <item><c>info/exclude</c> of that repository and the .gitignore files of the folders
/// from its top down to the root apply with their own folder as the base;</item>
/// <item>inside the root every folder that is not ignored is searched for a .gitignore;
/// ignored folders, ".git", the folders of the program and links are not entered, so a
/// .gitignore inside them is never read — Git does not read it either.</item>
/// </list>
/// <para>A chosen file (<see cref="GitIgnoreMode.Custom"/>) applies to the whole scan root,
/// wherever it lies, like Git's exclude files: its patterns are relative to the root.</para>
/// <para>Outside a repository the .gitignore files of the root and its folders still apply:
/// a folder with a .gitignore picks it up by itself. Nested repositories inside the root
/// keep their .gitignore files; <c>core.excludesFile</c> (the global ignore file of the
/// user) is not read.</para>
/// </remarks>
public sealed class GitIgnoreLoader : IGitIgnoreLoader
{
    public const string FileName = ".gitignore";

    private static readonly EnumerationOptions DirectoryEnumeration = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        // Hidden folders are searched like any other; links are not followed (Git does not follow them).
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    private readonly ILogger<GitIgnoreLoader> _logger;

    public GitIgnoreLoader(ILogger<GitIgnoreLoader> logger)
    {
        _logger = logger;
    }

    public GitIgnoreLoadResult Load(GitIgnoreLoadRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.RootPath);
        var root = Path.GetFullPath(request.RootPath);
        return request.Mode switch
        {
            GitIgnoreMode.Off => GitIgnoreLoadResult.None(GitIgnoreMode.Off),
            GitIgnoreMode.Custom => LoadCustom(root, request),
            _ => LoadAuto(root, request, cancellationToken)
        };
    }

    /// <summary>The Git repository that contains <paramref name="rootPath"/>; null outside a repository.</summary>
    public static GitRepositoryLocation? FindRepository(string rootPath)
    {
        try
        {
            for (var directory = new DirectoryInfo(Path.GetFullPath(rootPath)); directory is not null; directory = directory.Parent)
            {
                var dotGit = Path.Combine(directory.FullName, ".git");
                if (Directory.Exists(dotGit))
                {
                    return new GitRepositoryLocation(directory.FullName, Path.Combine(ResolveCommonDirectory(dotGit), "info", "exclude"));
                }

                if (File.Exists(dotGit))
                {
                    var gitDirectory = ReadGitDirectoryFile(dotGit);
                    return new GitRepositoryLocation(
                        directory.FullName,
                        gitDirectory is null ? null : Path.Combine(ResolveCommonDirectory(gitDirectory), "info", "exclude"));
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // An unreadable folder above the root: treat the root as outside a repository.
        }

        return null;
    }

    private GitIgnoreLoadResult LoadCustom(string root, GitIgnoreLoadRequest request)
    {
        var options = new ScanOptions { GitIgnoreMode = GitIgnoreMode.Custom, GitIgnorePath = request.CustomPath ?? string.Empty };
        var path = options.ResolveCustomGitIgnorePath(root);
        if (path is null)
        {
            return GitIgnoreLoadResult.None(GitIgnoreMode.Custom, "No .gitignore file is chosen.");
        }

        if (!File.Exists(path))
        {
            // Watched all the same: the file applies as soon as it is created.
            return new GitIgnoreLoadResult(GitIgnoreMode.Custom, null, [], [path], null, $"missing:{path}", $"The file was not found: {path}");
        }

        var lines = TryReadLines(path, out var problem);
        if (lines is null)
        {
            return new GitIgnoreLoadResult(GitIgnoreMode.Custom, null, [], [path], null, $"unreadable:{path}", problem);
        }

        // A chosen file applies to the whole root, wherever it lies (like Git's exclude files).
        var file = new GitIgnoreRuleFile(path, root, lines);
        var filter = GitIgnoreFilter.Combine(root, [file]);
        return new GitIgnoreLoadResult(
            GitIgnoreMode.Custom,
            filter.IsEmpty ? null : filter,
            [new GitIgnoreSource(path, GitIgnoreSourceKind.Custom, filter.PatternCount)],
            [path],
            null,
            CreateSignature(GitIgnoreMode.Custom, root, [file]));
    }

    private GitIgnoreLoadResult LoadAuto(string root, GitIgnoreLoadRequest request, CancellationToken cancellationToken)
    {
        var files = new List<(GitIgnoreRuleFile File, GitIgnoreSourceKind Kind)>();
        var watched = new List<string>();
        var problems = new List<string>();
        var repository = FindRepository(root);
        if (repository is not null)
        {
            if (repository.ExcludeFilePath is { } excludePath)
            {
                watched.Add(excludePath);
                AddIfExists(excludePath, repository.TopDirectory, GitIgnoreSourceKind.InfoExclude, isExcludeFile: true);
            }

            // The folders from the top of the repository down to the root (the root's own file comes next).
            var relative = Path.GetRelativePath(repository.TopDirectory, root);
            var directory = repository.TopDirectory;
            if (relative != ".")
            {
                foreach (var segment in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                {
                    var path = Path.Combine(directory, FileName);
                    watched.Add(path);
                    AddIfExists(path, directory, GitIgnoreSourceKind.Ancestor, isExcludeFile: false);
                    directory = Path.Combine(directory, segment);
                }
            }
        }

        var rootFile = Path.Combine(root, FileName);
        watched.Add(rootFile);
        AddIfExists(rootFile, root, GitIgnoreSourceKind.Root, isExcludeFile: false);

        if (request.IncludeNested)
        {
            foreach (var nested in FindNested(root, files.Select(item => item.File).ToList(), request.ExcludedDirectories, problems, cancellationToken))
            {
                files.Add((nested, GitIgnoreSourceKind.Nested));
            }
        }

        var filter = GitIgnoreFilter.Combine(root, files.Select(item => item.File));
        var sources = files
            .Select(item => new GitIgnoreSource(item.File.FilePath, item.Kind, item.File.Patterns.Count))
            .OrderBy(source => source.Kind switch
            {
                GitIgnoreSourceKind.Root => 0,
                GitIgnoreSourceKind.Nested => 1,
                GitIgnoreSourceKind.Ancestor => 2,
                _ => 3
            })
            .ThenBy(source => source.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new GitIgnoreLoadResult(
            GitIgnoreMode.Auto,
            filter.IsEmpty ? null : filter,
            sources,
            watched,
            repository?.TopDirectory,
            CreateSignature(GitIgnoreMode.Auto, root, files.Select(item => item.File)),
            problems.Count == 0 ? null : string.Join(Environment.NewLine, problems));

        void AddIfExists(string path, string baseDirectory, GitIgnoreSourceKind kind, bool isExcludeFile)
        {
            if (!File.Exists(path))
            {
                return;
            }

            var lines = TryReadLines(path, out var problem);
            if (lines is null)
            {
                problems.Add(problem!);
                return;
            }

            files.Add((new GitIgnoreRuleFile(path, baseDirectory, lines, isExcludeFile), kind));
        }
    }

    /// <summary>
    /// The .gitignore files of the folders inside the root that Git would visit: a folder
    /// ignored by the rules found so far is not entered.
    /// </summary>
    private List<GitIgnoreRuleFile> FindNested(
        string root,
        IReadOnlyList<GitIgnoreRuleFile> outerFiles,
        IReadOnlyList<string> excludedDirectories,
        List<string> problems,
        CancellationToken cancellationToken)
    {
        var nested = new List<GitIgnoreRuleFile>();
        var filter = GitIgnoreFilter.Combine(root, outerFiles);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            if (!FilePaths.AreSame(directory, root))
            {
                var path = Path.Combine(directory, FileName);
                if (File.Exists(path))
                {
                    var lines = TryReadLines(path, out var problem);
                    if (lines is null)
                    {
                        problems.Add(problem!);
                    }
                    else
                    {
                        nested.Add(new GitIgnoreRuleFile(path, directory, lines));
                        // Its rules decide which of its folders are entered.
                        filter = GitIgnoreFilter.Combine(root, [.. outerFiles, .. nested]);
                    }
                }
            }

            string[] subdirectories;
            try
            {
                subdirectories = Directory.GetDirectories(directory, "*", DirectoryEnumeration);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            // Reverse order on the stack: the folders are visited alphabetically.
            Array.Sort(subdirectories, StringComparer.OrdinalIgnoreCase);
            for (var index = subdirectories.Length - 1; index >= 0; index--)
            {
                var subdirectory = subdirectories[index];
                if (Path.GetFileName(subdirectory).Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                    excludedDirectories.Any(excluded => FilePaths.IsSameOrInside(subdirectory, excluded)))
                {
                    continue;
                }

                var relativePath = Path.GetRelativePath(root, subdirectory).Replace('\\', '/');
                if (!filter.IsIgnored(relativePath, isDirectory: true))
                {
                    pending.Push(subdirectory);
                }
            }
        }

        return nested;
    }

    private string[]? TryReadLines(string path, out string? problem)
    {
        try
        {
            problem = null;
            return File.ReadAllLines(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problem = $"Could not read {path}: {exception.Message}";
            _logger.LogWarning(exception, "The ignore file {GitIgnorePath} could not be read.", path);
            return null;
        }
    }

    /// <summary>The mode, the root, and every file with its content: equal signatures mean equal rules.</summary>
    private static string CreateSignature(GitIgnoreMode mode, string root, IEnumerable<GitIgnoreRuleFile> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Append(string text) => hash.AppendData(Encoding.UTF8.GetBytes(text + "\n"));
        Append(mode.ToString());
        Append(root);
        foreach (var file in files)
        {
            Append(file.FilePath);
            Append(file.BaseDirectory);
            Append(file.IsExcludeFile ? "exclude" : "gitignore");
            foreach (var line in file.Lines)
            {
                Append(line);
            }

            Append("\u0000");
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string? ReadGitDirectoryFile(string dotGitFile)
    {
        var line = File.ReadLines(dotGitFile).FirstOrDefault()?.Trim();
        const string prefix = "gitdir:";
        if (line is null || !line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var path = line[prefix.Length..].Trim();
        return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(Path.GetDirectoryName(dotGitFile)!, path));
    }

    /// <summary>A worktree keeps <c>info/exclude</c> in the common folder of the repository.</summary>
    private static string ResolveCommonDirectory(string gitDirectory)
    {
        var commonDirFile = Path.Combine(gitDirectory, "commondir");
        if (!File.Exists(commonDirFile))
        {
            return gitDirectory;
        }

        var path = File.ReadLines(commonDirFile).FirstOrDefault()?.Trim();
        return string.IsNullOrEmpty(path)
            ? gitDirectory
            : Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(gitDirectory, path));
    }
}

/// <param name="TopDirectory">The top folder of the work tree.</param>
/// <param name="ExcludeFilePath">Its <c>info/exclude</c> (which may not exist); null when the ".git" file cannot be read.</param>
public sealed record GitRepositoryLocation(string TopDirectory, string? ExcludeFilePath);
