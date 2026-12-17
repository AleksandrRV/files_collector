namespace FilesCollector.Core.FileSystem;

/// <summary>
/// File name rules of Windows. They are applied on every system, so names (of presets,
/// exports and reports) are validated and sanitized the same way in tests on Linux.
/// </summary>
public static class FileNames
{
    private static readonly System.Buffers.SearchValues<char> InvalidCharacters = System.Buffers.SearchValues.Create(
        "<>:\"/\\|?*" +
        "\u0000\u0001\u0002\u0003\u0004\u0005\u0006\u0007\u0008\u0009\u000A\u000B\u000C\u000D\u000E\u000F" +
        "\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001A\u001B\u001C\u001D\u001E\u001F");

    /// <summary>True when <paramref name="name"/> contains a character Windows does not allow in file names.</summary>
    public static bool ContainsInvalidCharacters(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.AsSpan().IndexOfAny(InvalidCharacters) >= 0;
    }

    /// <summary>
    /// Replaces the characters Windows does not allow in file names with '_'.
    /// </summary>
    /// <param name="name">The name to sanitize; it is trimmed first.</param>
    /// <param name="fallback">Used when nothing usable is left.</param>
    /// <param name="replaceWhitespace">Also replace spaces and other white space with '_'.</param>
    public static string Sanitize(string? name, string fallback, bool replaceWhitespace = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fallback);
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return fallback;
        }

        var characters = trimmed.ToCharArray();
        for (var index = 0; index < characters.Length; index++)
        {
            if (InvalidCharacters.Contains(characters[index]) || (replaceWhitespace && char.IsWhiteSpace(characters[index])))
            {
                characters[index] = '_';
            }
        }

        var sanitized = new string(characters).Trim();
        return string.IsNullOrWhiteSpace(sanitized) ? fallback : sanitized;
    }
}
