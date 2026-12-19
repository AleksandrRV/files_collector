using FilesCollector.Core.Planning;

namespace FilesCollector.Presentation;

/// <summary>
/// The files of a plan and the folders that hold them, in tree order (a folder, then what is
/// inside it), ready to be searched by a part of their path.
/// </summary>
/// <remarks>
/// Built once for a set of files: a plan calculated again after a rule change has the same
/// files, so the index stays (<see cref="HasSameFiles"/>). A search is one pass over the
/// paths with no allocation per item; 100 000 files take a few milliseconds.
/// </remarks>
public sealed class FileSearchIndex
{
    private readonly SearchResultItem[] _items;
    private readonly string[] _filePaths;
    private readonly long?[] _fileSizes;

    private FileSearchIndex(SearchResultItem[] items, string[] filePaths, long?[] fileSizes, int folderCount)
    {
        _items = items;
        _filePaths = filePaths;
        _fileSizes = fileSizes;
        FolderCount = folderCount;
    }

    public int FileCount => _filePaths.Length;

    public int FolderCount { get; }

    /// <summary>Files and folders in tree order.</summary>
    public IReadOnlyList<SearchResultItem> Items => _items;

    /// <summary>
    /// Indexes the files of <paramref name="plan"/> (paths from the scan root, with <c>/</c>)
    /// and their folders. Rows of <paramref name="previous"/> are reused for the same paths,
    /// so a list control keeps them selected.
    /// </summary>
    internal static FileSearchIndex Create(CollectionPlan plan, string scanRoot, ISearchResultContext context, FileSearchIndex? previous = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        // Exact paths: on a case-sensitive file system "Readme" and "README" are two files.
        Dictionary<(bool, string), SearchResultItem>? reusable = null;
        if (previous is not null)
        {
            reusable = new Dictionary<(bool, string), SearchResultItem>(previous._items.Length);
            foreach (var item in previous._items)
            {
                reusable.TryAdd((item.IsDirectory, item.RelativePath), item);
            }
        }

        var files = plan.Items;
        var filePaths = new string[files.Count];
        var fileSizes = new long?[files.Count];
        var items = new List<SearchResultItem>(files.Count + (files.Count / 8));
        var folderSizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var folderLookup = folderSizes.GetAlternateLookup<ReadOnlySpan<char>>();
        for (var index = 0; index < files.Count; index++)
        {
            var file = files[index];
            filePaths[index] = file.RelativePath;
            fileSizes[index] = file.SizeBytes;
            items.Add(Reuse(reusable, file.RelativePath, file.FullPath, isDirectory: false, file.SizeBytes) ??
                new SearchResultItem(context, file.RelativePath, file.FullPath, isDirectory: false, file.SizeBytes));

            // Every folder on the way up holds the file and counts its size.
            var path = file.RelativePath.AsSpan();
            for (var separator = path.LastIndexOf('/'); separator > 0; separator = path[..separator].LastIndexOf('/'))
            {
                var folder = path[..separator];
                folderLookup.TryGetValue(folder, out var size);
                folderLookup[folder] = size + (file.SizeBytes ?? 0);
            }
        }

        foreach (var (folder, size) in folderSizes)
        {
            var fullPath = Path.Combine(scanRoot, folder.Replace('/', Path.DirectorySeparatorChar));
            items.Add(Reuse(reusable, folder, fullPath, isDirectory: true, size) ??
                new SearchResultItem(context, folder, fullPath, isDirectory: true, size));
        }

        var array = items.ToArray();
        Array.Sort(array, TreeOrder.Instance);
        return new FileSearchIndex(array, filePaths, fileSizes, folderSizes.Count);
    }

    /// <summary>Whether <paramref name="plan"/> has the same files, with the same sizes, in the same order.</summary>
    public bool HasSameFiles(CollectionPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var files = plan.Items;
        if (files.Count != _filePaths.Length)
        {
            return false;
        }

        for (var index = 0; index < files.Count; index++)
        {
            // Mostly the same string objects, so the comparison is a reference check.
            if (!string.Equals(files[index].RelativePath, _filePaths[index], StringComparison.Ordinal) || files[index].SizeBytes != _fileSizes[index])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The files (and, with <paramref name="includeFolders"/>, the folders) whose path from the
    /// scan root contains <paramref name="query"/>, in tree order. The query is normalized
    /// with <see cref="NormalizeQuery"/>.
    /// </summary>
    public List<SearchResultItem> Find(string query, bool matchCase, bool includeFolders)
    {
        ArgumentNullException.ThrowIfNull(query);
        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var results = new List<SearchResultItem>();
        foreach (var item in _items)
        {
            if ((includeFolders || !item.IsDirectory) && item.RelativePath.Contains(query, comparison))
            {
                results.Add(item);
            }
        }

        return results;
    }

    /// <summary>
    /// The text to look for in the paths: without the spaces around it, with <c>\</c> as
    /// <c>/</c> (both mean the same), and without the scan root when a full path inside it
    /// was pasted.
    /// </summary>
    public static string NormalizeQuery(string text, string scanRoot)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(scanRoot);
        var query = text.Trim().Replace('\\', '/');
        var root = scanRoot.Replace('\\', '/').TrimEnd('/');
        if (root.Length > 0 && query.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
            (query.Length == root.Length || query[root.Length] == '/'))
        {
            query = query[root.Length..].TrimStart('/');
        }

        return query;
    }

    /// <summary>The row of the previous index for the same item; none for the same path under another root.</summary>
    private static SearchResultItem? Reuse(Dictionary<(bool, string), SearchResultItem>? reusable, string relativePath, string fullPath, bool isDirectory, long? sizeBytes)
    {
        if (reusable is null || !reusable.TryGetValue((isDirectory, relativePath), out var item) ||
            !string.Equals(item.FullPath, fullPath, StringComparison.Ordinal))
        {
            return null;
        }

        item.SizeBytes = sizeBytes;
        return item;
    }

    /// <summary>
    /// Paths compared without regard to case, part by part: <c>src</c>, <c>src/a.cs</c>,
    /// <c>src/b/c.cs</c>, <c>src.txt</c> — a folder comes right before what is inside it.
    /// </summary>
    internal sealed class TreeOrder : IComparer<SearchResultItem>
    {
        public static readonly TreeOrder Instance = new();

        public int Compare(SearchResultItem? x, SearchResultItem? y)
        {
            return ComparePaths(x?.RelativePath, y?.RelativePath);
        }

        public static int ComparePaths(string? x, string? y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }

            if (x is null || y is null)
            {
                return x is null ? -1 : 1;
            }

            var length = Math.Min(x.Length, y.Length);
            // Paths of one folder share a long beginning: skip it at once.
            for (var index = x.AsSpan(0, length).CommonPrefixLength(y.AsSpan(0, length)); index < length; index++)
            {
                var a = x[index];
                var b = y[index];
                if (a == b)
                {
                    continue;
                }

                // The separator sorts before every other character.
                if (a == '/' || b == '/')
                {
                    return a == '/' ? -1 : 1;
                }

                var difference = ToUpper(a) - ToUpper(b);
                if (difference != 0)
                {
                    return difference;
                }
            }

            var lengthDifference = x.Length.CompareTo(y.Length);
            return lengthDifference != 0 ? lengthDifference : string.CompareOrdinal(x, y);
        }

        /// <summary>Like <see cref="char.ToUpperInvariant"/>, without the table lookup for ASCII.</summary>
        private static int ToUpper(char character)
        {
            return character < 128
                ? character is >= 'a' and <= 'z' ? character - ('a' - 'A') : character
                : char.ToUpperInvariant(character);
        }
    }
}
