namespace FilesCollector.Presentation;

/// <summary>Formatting shared by the view models.</summary>
internal static class DisplayFormat
{
    /// <summary>"512 B", "1.5 KiB", "3.2 MiB" (in the current culture).</summary>
    public static string Size(long sizeBytes)
    {
        return sizeBytes switch
        {
            < 1024 => $"{sizeBytes} B",
            < 1024 * 1024 => $"{sizeBytes / 1024d:F1} KiB",
            _ => $"{sizeBytes / 1024d / 1024d:F1} MiB"
        };
    }

    /// <summary>"~800 tokens", "~13K tokens", "~1.3M tokens" (rounded up, in the current culture).</summary>
    public static string Tokens(long tokens)
    {
        return tokens switch
        {
            < 1000 => $"~{tokens} tokens",
            < 1_000_000 => $"~{(tokens + 999) / 1000}K tokens",
            _ => $"~{Math.Ceiling(tokens / 100_000d) / 10:F1}M tokens"
        };
    }

    /// <summary>"1 file", "12 files".</summary>
    public static string Files(int count)
    {
        return count == 1 ? "1 file" : $"{count} files";
    }
}
