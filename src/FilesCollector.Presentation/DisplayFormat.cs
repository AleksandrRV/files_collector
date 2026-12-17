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
}
