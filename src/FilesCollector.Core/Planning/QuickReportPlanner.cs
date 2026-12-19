using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;

namespace FilesCollector.Core.Planning;

/// <summary>What a line of the quick report names.</summary>
public enum QuickReportLineStatus
{
    /// <summary>A file: it goes into the report whatever the filters of the preset say.</summary>
    File,

    /// <summary>A folder: the files inside it go into the report (through the filters, if chosen).</summary>
    Folder,

    /// <summary>The same file or folder as an earlier line; adds nothing.</summary>
    Duplicate,

    NotFound,

    /// <summary>A path outside the scan root (or <c>..</c> leading out of it).</summary>
    OutsideRoot,

    /// <summary>A folder of Files Collector itself (reports, cache, logs): never collected.</summary>
    ProgramFolder,

    /// <summary>Not a path: wildcards or characters a path cannot have.</summary>
    InvalidPath
}

/// <summary>A line of the quick report that names something (not empty, not a <c>#</c> comment).</summary>
/// <param name="LineNumber">From 1, counting every line of the text.</param>
/// <param name="Text">The line without the spaces around it, as typed.</param>
/// <param name="Path">The path: without quotes, with <c>/</c>, without a leading <c>./</c>; may be absolute.</param>
public sealed record QuickReportPathLine(int LineNumber, string Text, string Path);

/// <summary>The outcome of a line: what it names and what it adds to the report.</summary>
public sealed record QuickReportLine(int LineNumber, string Text, QuickReportLineStatus Status)
{
    /// <summary>The path from the scan root with <c>/</c> (empty for the root itself); null when the line names nothing.</summary>
    public string? RelativePath { get; init; }

    /// <summary>Files of the line in the report (not excluded).</summary>
    public int IncludedFiles { get; init; }

    /// <summary>Files of a folder left out by the filters of the preset (or excluded otherwise).</summary>
    public int LeftOutFiles { get; init; }

    /// <summary>The size of the included files.</summary>
    public long IncludedBytes { get; init; }

    /// <summary>The mode of a file in the report.</summary>
    public CollectionMode? Mode { get; init; }

    /// <summary>Why a file gets another mode than the chosen one (binary, too large, unavailable, ...).</summary>
    public string? Reason { get; init; }

    /// <summary>The earlier line a duplicate repeats.</summary>
    public int? DuplicateOfLine { get; init; }

    /// <summary>The line must be corrected before a report is made.</summary>
    public bool IsError => Status is QuickReportLineStatus.NotFound or QuickReportLineStatus.OutsideRoot
        or QuickReportLineStatus.ProgramFolder or QuickReportLineStatus.InvalidPath;
}

/// <summary>How the quick report treats what the lines name.</summary>
/// <param name="Mode">The mode of every file: Full or Signatures.</param>
/// <param name="ApplyPresetFilters">
/// Whether the files inside a listed folder go through the filters of the preset (hidden and
/// system files, patterns, extensions, .gitignore). A listed file is always taken.
/// </param>
/// <param name="ScanOptions">The preset's options: its filters, the size limit and the treatment of binary files.</param>
/// <param name="ExtensionRules">The preset's extensions: a disabled or excluded extension is a filter too.</param>
/// <param name="GitIgnore">The preset's .gitignore rules, applied to folder contents with the filters.</param>
/// <param name="ContentProbe">Known binary files are listed instead of rendered, as in the report.</param>
public sealed record QuickReportOptions(
    CollectionMode Mode,
    bool ApplyPresetFilters,
    ScanOptions ScanOptions,
    IReadOnlyList<ExtensionRule> ExtensionRules,
    GitIgnoreFilter? GitIgnore = null,
    IFileContentProbe? ContentProbe = null);

/// <summary>The lines checked one by one and the plan of the report they make.</summary>
public sealed record QuickReportResult(IReadOnlyList<QuickReportLine> Lines, CollectionPlan Plan)
{
    public bool HasErrors => Lines.Any(line => line.IsError);

    /// <summary>Lines that name a file or a folder that exists.</summary>
    public bool HasItems => Lines.Any(line => line.Status is QuickReportLineStatus.File or QuickReportLineStatus.Folder);
}

/// <summary>
/// The plan of a quick report: one file or folder per line instead of the rules of a preset.
/// </summary>
/// <remarks>
/// <para>
/// A line holds a path from the scan root or a full path inside it, with <c>/</c> or <c>\</c>,
/// in quotes or not, with or without a leading <c>./</c>. Empty lines and lines starting with
/// <c>#</c> are skipped.
/// </para>
/// <para>
/// Files are found in the inventory of the root; what the inventory does not hold (a file
/// created a moment ago, version-control metadata) is looked up on disk. A listed file goes
/// into the report as named, with the chosen mode. The files inside a listed folder go in
/// with the chosen mode too, through the filters of the preset when
/// <see cref="QuickReportOptions.ApplyPresetFilters"/> is set. The size limit, file links and
/// binary content are handled as in every report: such a file is listed, not rendered.
/// </para>
/// </remarks>
public sealed class QuickReportPlanner
{
    private readonly ICollectionPlanner _planner;
    private readonly IFileSystem _fileSystem;

    public QuickReportPlanner(ICollectionPlanner planner, IFileSystem fileSystem)
    {
        _planner = planner;
        _fileSystem = fileSystem;
    }

    /// <summary>The lines that name something, cleaned up (see <see cref="QuickReportPathLine.Path"/>).</summary>
    public static IReadOnlyList<QuickReportPathLine> ParseLines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = new List<QuickReportPathLine>();
        var lineNumber = 0;
        foreach (var rawLine in text.Split('\n'))
        {
            lineNumber++;
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            lines.Add(new QuickReportPathLine(lineNumber, line, CleanPath(line)));
        }

        return lines;
    }

    /// <summary>Checks every line and builds the plan of the report.</summary>
    /// <param name="text">The lines.</param>
    /// <param name="scanRoot">The scan root the paths start from.</param>
    /// <param name="inventory">The inventory of the scan root.</param>
    /// <param name="excludedDirectories">The folders of Files Collector inside the root: never collected.</param>
    /// <param name="options">The mode and the filters.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public QuickReportResult Build(
        string text,
        string scanRoot,
        FileInventorySnapshot inventory,
        IReadOnlyCollection<string> excludedDirectories,
        QuickReportOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(scanRoot);
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(excludedDirectories);
        ArgumentNullException.ThrowIfNull(options);

        var filesByPath = new Dictionary<string, FileInventoryEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in inventory.Files)
        {
            filesByPath.TryAdd(file.RelativePath, file);
        }

        // What each line names; the plan is built from all of them at once.
        var resolved = new List<(QuickReportPathLine Line, QuickReportLineStatus Status, string? RelativePath, int? DuplicateOf)>();
        var seen = new Dictionary<(bool IsFolder, string Path), int>();
        var explicitFiles = new Dictionary<string, FileInventoryEntry>(StringComparer.OrdinalIgnoreCase);
        var folders = new List<string>();
        foreach (var line in ParseLines(text))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (status, relativePath, fullPath) = Resolve(line.Path, scanRoot, excludedDirectories);
            if (status is QuickReportLineStatus.File)
            {
                // A path inside the root: a file of the inventory, or on disk.
                status = QuickReportLineStatus.NotFound;
                if (filesByPath.TryGetValue(relativePath!, out var file))
                {
                    explicitFiles.TryAdd(file.RelativePath, file);
                    status = QuickReportLineStatus.File;
                    relativePath = file.RelativePath;
                }
                else if (relativePath!.Length == 0 || HasFilesInside(inventory, relativePath))
                {
                    status = QuickReportLineStatus.Folder;
                }
                else if (FindOnDisk(fullPath!, excludedDirectories) is { } entry)
                {
                    if (entry.Kind == EntryKind.Directory)
                    {
                        status = QuickReportLineStatus.Folder;
                    }
                    else
                    {
                        var onDisk = new FileInventoryEntry(entry.FullPath, relativePath, FileExtensions.FromFileName(entry.Name), entry.SizeBytes,
                            entry.IsHidden, entry.IsSystem, entry.IsAccessible, entry.AccessError, entry.IsReparsePoint);
                        explicitFiles.TryAdd(relativePath, onDisk);
                        status = QuickReportLineStatus.File;
                    }
                }
            }

            int? duplicateOf = null;
            if (status is QuickReportLineStatus.File or QuickReportLineStatus.Folder)
            {
                var key = (status == QuickReportLineStatus.Folder, relativePath!.ToUpperInvariant());
                if (seen.TryGetValue(key, out var firstLine))
                {
                    duplicateOf = firstLine;
                    status = QuickReportLineStatus.Duplicate;
                }
                else
                {
                    seen.Add(key, line.LineNumber);
                    if (key.Item1)
                    {
                        folders.Add(relativePath);
                    }
                }
            }

            resolved.Add((line, status, relativePath, duplicateOf));
        }

        var plan = CreatePlan(inventory, explicitFiles, folders, options, cancellationToken);
        var itemsByPath = plan.Items.ToDictionary(item => item.RelativePath, StringComparer.OrdinalIgnoreCase);
        var lines = resolved.Select(entry => Describe(entry.Line, entry.Status, entry.RelativePath, entry.DuplicateOf, inventory, itemsByPath, plan)).ToList();
        return new QuickReportResult(lines, plan);
    }

    /// <summary>The path as typed, without quotes, with <c>/</c> and without a leading <c>./</c>.</summary>
    private static string CleanPath(string line)
    {
        var path = line;
        if (path.Length >= 2 && (path[0], path[^1]) is ('"', '"') or ('\'', '\''))
        {
            path = path[1..^1].Trim();
        }

        path = path.Replace('\\', '/');
        while (path.StartsWith("./", StringComparison.Ordinal))
        {
            path = path[2..].TrimStart('/');
        }

        return path;
    }

    /// <summary>
    /// The relative and the full path of a line; the status is <see cref="QuickReportLineStatus.File"/>
    /// for any path inside the root (what it names is decided later) or the reason it names nothing.
    /// </summary>
    private static (QuickReportLineStatus Status, string? RelativePath, string? FullPath) Resolve(string path, string scanRoot, IReadOnlyCollection<string> excludedDirectories)
    {
        if (path.Contains('*', StringComparison.Ordinal) || path.Contains('?', StringComparison.Ordinal) || path.Contains('\0', StringComparison.Ordinal))
        {
            return (QuickReportLineStatus.InvalidPath, null, null);
        }

        string fullPath;
        try
        {
            var systemPath = path.Replace('/', Path.DirectorySeparatorChar);
            var rootRelative = Path.GetFullPath(Path.Combine(scanRoot, systemPath.TrimStart(Path.DirectorySeparatorChar)));
            fullPath = Path.IsPathFullyQualified(systemPath) ? Path.GetFullPath(systemPath) : rootRelative;
            // "/src/a.cs" means the root's "src/a.cs". On Windows it is not a full path anyway;
            // where it is one, the root's file is meant when the full path is outside the root
            // and the root has such a file or folder.
            if (!FilePaths.IsSameOrInside(fullPath, scanRoot) && path.StartsWith('/') && !path.StartsWith("//", StringComparison.Ordinal) &&
                (File.Exists(rootRelative) || Directory.Exists(rootRelative)))
            {
                fullPath = rootRelative;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return (QuickReportLineStatus.InvalidPath, null, null);
        }

        if (!FilePaths.IsSameOrInside(fullPath, scanRoot))
        {
            return (QuickReportLineStatus.OutsideRoot, null, null);
        }

        var relativePath = RuleSet.NormalizeRelativePath(Path.GetRelativePath(scanRoot, fullPath));
        if (excludedDirectories.Any(directory => FilePaths.IsSameOrInside(fullPath, directory)))
        {
            return (QuickReportLineStatus.ProgramFolder, relativePath, null);
        }

        return (QuickReportLineStatus.File, relativePath, Path.TrimEndingDirectorySeparator(fullPath));
    }

    private static bool HasFilesInside(FileInventorySnapshot inventory, string folder)
    {
        return inventory.Files.Any(file => IsInside(file.RelativePath, folder));
    }

    /// <summary>Whether a path lies in a folder (the root, "", holds everything).</summary>
    private static bool IsInside(string relativePath, string folder)
    {
        return folder.Length == 0 ||
            (relativePath.Length > folder.Length && relativePath[folder.Length] == '/' && relativePath.StartsWith(folder, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The entry of a path on disk, found in the listing of its folder; null when there is none.</summary>
    private FileSystemEntry? FindOnDisk(string fullPath, IReadOnlyCollection<string> excludedDirectories)
    {
        var parent = Path.GetDirectoryName(fullPath);
        var name = Path.GetFileName(fullPath);
        if (parent is null || name.Length == 0)
        {
            return null;
        }

        var listing = _fileSystem.GetChildren(parent, excludedDirectories);
        return listing.Entries.FirstOrDefault(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private CollectionPlan CreatePlan(
        FileInventorySnapshot inventory,
        Dictionary<string, FileInventoryEntry> explicitFiles,
        List<string> folders,
        QuickReportOptions options,
        CancellationToken cancellationToken)
    {
        // Named files: no filter, only what every report does (size limit, links, binary content).
        var openOptions = options.ScanOptions.Clone();
        openOptions.IncludeAllExtensions = true;
        openOptions.IncludeHidden = true;
        openOptions.IncludeSystem = true;
        openOptions.IncludePatterns = [];
        openOptions.ExcludePatterns = [];
        var explicitPlan = _planner.CreatePlan(
            Snapshot(inventory.RootPath, explicitFiles.Values),
            new RuleSet(),
            [],
            openOptions,
            gitIgnore: null,
            options.Mode,
            options.ContentProbe,
            cancellationToken);

        // The contents of the folders, without the named files.
        var folderFiles = folders.Count == 0
            ? []
            : inventory.Files.Where(file => !explicitFiles.ContainsKey(file.RelativePath) && folders.Exists(folder => IsInside(file.RelativePath, folder))).ToList();
        var folderPlan = options.ApplyPresetFilters
            ? _planner.CreatePlan(
                Snapshot(inventory.RootPath, folderFiles),
                new RuleSet(),
                // An extension the preset collects takes the chosen mode; a disabled or excluded one stays a filter.
                options.ExtensionRules.Select(rule => rule.Enabled && rule.Mode != CollectionMode.Excluded ? rule with { Mode = options.Mode } : rule).ToList(),
                options.ScanOptions,
                options.GitIgnore,
                options.Mode,
                options.ContentProbe,
                cancellationToken)
            : _planner.CreatePlan(Snapshot(inventory.RootPath, folderFiles), new RuleSet(), [], openOptions, gitIgnore: null, options.Mode, options.ContentProbe, cancellationToken);

        var items = explicitPlan.Items.Concat(folderPlan.Items)
            .OrderBy(item => item.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var extensionCounts = items
            .GroupBy(item => FileExtensions.FromFileName(Path.GetFileName(item.RelativePath)), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        return new CollectionPlan(items, extensionCounts);
    }

    private static FileInventorySnapshot Snapshot(string rootPath, IEnumerable<FileInventoryEntry> files)
    {
        return new FileInventorySnapshot { RootPath = rootPath, Files = files.ToList() };
    }

    private static QuickReportLine Describe(
        QuickReportPathLine line,
        QuickReportLineStatus status,
        string? relativePath,
        int? duplicateOf,
        FileInventorySnapshot inventory,
        Dictionary<string, CollectionPlanItem> itemsByPath,
        CollectionPlan plan)
    {
        var result = new QuickReportLine(line.LineNumber, line.Text, status) { RelativePath = relativePath, DuplicateOfLine = duplicateOf };
        switch (status)
        {
            case QuickReportLineStatus.File when itemsByPath.TryGetValue(relativePath!, out var item):
                var included = item.Mode != CollectionMode.Excluded;
                return result with
                {
                    IncludedFiles = included ? 1 : 0,
                    LeftOutFiles = included ? 0 : 1,
                    IncludedBytes = included ? item.SizeBytes ?? 0 : 0,
                    Mode = item.Mode,
                    Reason = item.Reason
                };
            case QuickReportLineStatus.Folder:
                var inside = plan.Items.Where(planItem => IsInside(planItem.RelativePath, relativePath!) && planItem.Mode != CollectionMode.Excluded).ToList();
                var total = inventory.Files.Count(file => IsInside(file.RelativePath, relativePath!));
                return result with
                {
                    IncludedFiles = inside.Count,
                    LeftOutFiles = Math.Max(0, total - inside.Count),
                    IncludedBytes = inside.Sum(planItem => planItem.SizeBytes ?? 0)
                };
            default:
                return result;
        }
    }
}
