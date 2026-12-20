using System.Text.Json;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Inventory;

namespace FilesCollector.Infrastructure.Inventory;

/// <summary>
/// The compact inventory cache (schema 4): relative paths only, grouped by directory, each
/// file a small array instead of an object with property names. Written and read as a stream
/// (no reflection), so a large inventory is cheap to save and to load.
/// </summary>
/// <remarks>
/// <code>
/// {"schema":4,"root":"C:\\project","createdAt":"…","followsReparsePoints":false,
///  "directories":["","src","src/app"],
///  "files":[[1,"Program.cs",18,0],[0,"secret.txt",null,4,"Access denied"]]}
/// </code>
/// A file is <c>[directory index, name, size or null, flags, access error (only when not accessible)]</c>;
/// the flags are <see cref="Hidden"/>, <see cref="System"/>, <see cref="Inaccessible"/> and
/// <see cref="ReparsePoint"/>. Full paths, extensions and extension counts are derived on load.
/// </remarks>
internal static class InventoryCacheFormat
{
    public const int Hidden = 1;
    public const int System = 2;
    public const int Inaccessible = 4;
    public const int ReparsePoint = 8;

    public static void Write(Stream stream, FileInventorySnapshot snapshot)
    {
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false, SkipValidation = true });
        writer.WriteStartObject();
        writer.WriteNumber("schema", FileInventorySnapshot.CurrentSchemaVersion);
        writer.WriteString("root", snapshot.RootPath);
        writer.WriteString("createdAt", snapshot.CreatedAt);
        writer.WriteBoolean("followsReparsePoints", snapshot.FollowsReparsePoints);

        // Directories in order of first appearance; the files are in path order, so the
        // files of one directory mostly follow each other.
        var directoryIndexes = new Dictionary<string, int>(StringComparer.Ordinal);
        var directories = new List<string>();
        var fileDirectories = new int[snapshot.Files.Count];
        for (var index = 0; index < snapshot.Files.Count; index++)
        {
            var relativePath = snapshot.Files[index].RelativePath;
            var slash = relativePath.LastIndexOf('/');
            var directory = slash < 0 ? string.Empty : relativePath[..slash];
            if (!directoryIndexes.TryGetValue(directory, out var directoryIndex))
            {
                directoryIndex = directories.Count;
                directoryIndexes[directory] = directoryIndex;
                directories.Add(directory);
            }

            fileDirectories[index] = directoryIndex;
        }

        writer.WriteStartArray("directories");
        foreach (var directory in directories)
        {
            writer.WriteStringValue(directory);
        }

        writer.WriteEndArray();
        writer.WriteStartArray("files");
        for (var index = 0; index < snapshot.Files.Count; index++)
        {
            var file = snapshot.Files[index];
            var slash = file.RelativePath.LastIndexOf('/');
            writer.WriteStartArray();
            writer.WriteNumberValue(fileDirectories[index]);
            writer.WriteStringValue(slash < 0 ? file.RelativePath : file.RelativePath[(slash + 1)..]);
            if (file.SizeBytes is { } size)
            {
                writer.WriteNumberValue(size);
            }
            else
            {
                writer.WriteNullValue();
            }

            var flags = (file.IsHidden ? Hidden : 0) | (file.IsSystem ? System : 0) | (file.IsAccessible ? 0 : Inaccessible) | (file.IsReparsePoint ? ReparsePoint : 0);
            writer.WriteNumberValue(flags);
            if (!file.IsAccessible && file.AccessError is not null)
            {
                writer.WriteStringValue(file.AccessError);
            }

            writer.WriteEndArray();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    /// <summary>The snapshot, or null when the data is of another schema or damaged.</summary>
    public static FileInventorySnapshot? Read(ReadOnlySpan<byte> json)
    {
        try
        {
            return ReadCore(json);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            return null;
        }
    }

    private static FileInventorySnapshot? ReadCore(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Disallow });
        Expect(ref reader, JsonTokenType.StartObject);
        var snapshot = new FileInventorySnapshot();
        var schema = -1;
        var directories = new List<string>();
        var files = new List<(int Directory, string Name, long? Size, int Flags, string? Error)>();
        while (Read(ref reader) != JsonTokenType.EndObject)
        {
            var property = reader.GetString();
            Read(ref reader);
            switch (property)
            {
                case "schema":
                    schema = reader.GetInt32();
                    if (schema != FileInventorySnapshot.CurrentSchemaVersion)
                    {
                        return null;
                    }

                    break;
                case "root":
                    snapshot.RootPath = reader.GetString() ?? string.Empty;
                    break;
                case "createdAt":
                    snapshot.CreatedAt = reader.GetDateTimeOffset();
                    break;
                case "followsReparsePoints":
                    snapshot.FollowsReparsePoints = reader.GetBoolean();
                    break;
                case "directories":
                    ExpectCurrent(ref reader, JsonTokenType.StartArray);
                    while (Read(ref reader) != JsonTokenType.EndArray)
                    {
                        directories.Add(reader.GetString() ?? string.Empty);
                    }

                    break;
                case "files":
                    ExpectCurrent(ref reader, JsonTokenType.StartArray);
                    while (Read(ref reader) != JsonTokenType.EndArray)
                    {
                        ExpectCurrent(ref reader, JsonTokenType.StartArray);
                        Read(ref reader);
                        var directory = reader.GetInt32();
                        Read(ref reader);
                        var name = reader.GetString() ?? string.Empty;
                        Read(ref reader);
                        long? size = reader.TokenType == JsonTokenType.Null ? null : reader.GetInt64();
                        Read(ref reader);
                        var flags = reader.GetInt32();
                        string? error = null;
                        if (Read(ref reader) != JsonTokenType.EndArray)
                        {
                            error = reader.GetString();
                            Expect(ref reader, JsonTokenType.EndArray);
                        }

                        files.Add((directory, name, size, flags, error));
                    }

                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        if (schema != FileInventorySnapshot.CurrentSchemaVersion || string.IsNullOrEmpty(snapshot.RootPath))
        {
            return null;
        }

        snapshot.Files = new List<FileInventoryEntry>(files.Count);
        foreach (var (directory, name, size, flags, error) in files)
        {
            var parent = directories[directory];
            var relativePath = parent.Length == 0 ? name : parent + "/" + name;
            var fullPath = Path.Join(snapshot.RootPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
            var extension = FileExtensions.FromFileName(name);
            snapshot.Files.Add(new FileInventoryEntry(
                fullPath,
                relativePath,
                extension,
                size,
                (flags & Hidden) != 0,
                (flags & System) != 0,
                (flags & Inaccessible) == 0,
                error,
                (flags & ReparsePoint) != 0));
            snapshot.ExtensionCounts[extension] = snapshot.ExtensionCounts.TryGetValue(extension, out var count) ? count + 1 : 1;
        }

        return snapshot;
    }

    private static JsonTokenType Read(ref Utf8JsonReader reader)
    {
        if (!reader.Read())
        {
            throw new JsonException("The inventory cache ends too early.");
        }

        return reader.TokenType;
    }

    private static void Expect(ref Utf8JsonReader reader, JsonTokenType type)
    {
        Read(ref reader);
        ExpectCurrent(ref reader, type);
    }

    private static void ExpectCurrent(ref Utf8JsonReader reader, JsonTokenType type)
    {
        if (reader.TokenType != type)
        {
            throw new JsonException($"The inventory cache has {reader.TokenType} where {type} is expected.");
        }
    }
}
