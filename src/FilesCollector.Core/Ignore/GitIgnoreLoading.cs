using FilesCollector.Core.Presets;

namespace FilesCollector.Core.Ignore;

/// <summary>Finds and reads the ignore files a preset applies to a scan root.</summary>
public interface IGitIgnoreLoader
{
    /// <summary>
    /// Reads the ignore files. Never throws for missing or unreadable files: the problem is
    /// reported in <see cref="GitIgnoreLoadResult.Problem"/>.
    /// </summary>
    GitIgnoreLoadResult Load(GitIgnoreLoadRequest request, CancellationToken cancellationToken);
}

/// <summary>Watches the ignore files of a scan root, so that an edit applies at once.</summary>
public interface IGitIgnoreWatcher
{
    /// <summary>Calls <paramref name="changed"/> (on any thread) when one of the files is created, changed, renamed or deleted.</summary>
    /// <param name="rootPath">The scan root.</param>
    /// <param name="watchNested">Also watch every ".gitignore" inside the root (automatic mode).</param>
    /// <param name="files">Further files to watch, for example above the root or <c>info/exclude</c>.</param>
    /// <returns>Disposing it stops the watching.</returns>
    IDisposable Watch(string rootPath, bool watchNested, IReadOnlyCollection<string> files, Action changed);
}

/// <param name="RootPath">The scan root.</param>
/// <param name="Mode">The mode of the preset.</param>
/// <param name="CustomPath">For <see cref="GitIgnoreMode.Custom"/>: the file, relative to the root or absolute.</param>
/// <param name="ExcludedDirectories">Folders that are never looked into (the folders of the program).</param>
/// <param name="IncludeNested">
/// Whether the folders inside the root are searched for .gitignore files. A quick first
/// load reads only the files of the root and above it; the search follows in the background.
/// </param>
public sealed record GitIgnoreLoadRequest(
    string RootPath,
    GitIgnoreMode Mode,
    string? CustomPath,
    IReadOnlyList<string> ExcludedDirectories,
    bool IncludeNested = true);

/// <summary>Where an ignore file was found.</summary>
public enum GitIgnoreSourceKind
{
    /// <summary>The .gitignore of the scan root.</summary>
    Root,

    /// <summary>A .gitignore in a folder inside the root.</summary>
    Nested,

    /// <summary>A .gitignore in a folder above the root, inside the same repository.</summary>
    Ancestor,

    /// <summary><c>.git/info/exclude</c> of the repository.</summary>
    InfoExclude,

    /// <summary>The file chosen in the preset.</summary>
    Custom
}

/// <param name="FilePath">The absolute path of the file.</param>
/// <param name="RuleCount">Its patterns, without blank lines and comments.</param>
public sealed record GitIgnoreSource(string FilePath, GitIgnoreSourceKind Kind, int RuleCount);

/// <param name="Filter">The combined rules; null when there are none.</param>
/// <param name="Sources">The files read, in the order of precedence shown to the user.</param>
/// <param name="WatchedFiles">The files whose change requires a new load (besides the .gitignore files inside the root in automatic mode).</param>
/// <param name="RepositoryRoot">The top folder of the Git repository the root belongs to; null outside a repository.</param>
/// <param name="Signature">Identifies the rules (files and their content): an equal signature means an equal filter.</param>
/// <param name="Problem">Why the chosen file could not be used; null when there is no problem.</param>
public sealed record GitIgnoreLoadResult(
    GitIgnoreMode Mode,
    GitIgnoreFilter? Filter,
    IReadOnlyList<GitIgnoreSource> Sources,
    IReadOnlyList<string> WatchedFiles,
    string? RepositoryRoot,
    string Signature,
    string? Problem = null)
{
    /// <summary>Nothing is applied.</summary>
    public static GitIgnoreLoadResult None(GitIgnoreMode mode, string? problem = null) =>
        new(mode, null, [], [], null, $"none:{mode}:{problem}", problem);

    public int RuleCount => Sources.Sum(source => source.RuleCount);
}
