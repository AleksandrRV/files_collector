namespace FilesCollector.Core.Reporting;

/// <summary>
/// What the rest of the application may rely on in the text of a Markdown report: the
/// first line, the size estimate in tokens, and the number of files in the metadata block.
/// </summary>
public static class ReportFormat
{
    /// <summary>The first line of every report.</summary>
    public const string Marker = "<!-- files-collector-report: 1 -->";

    private const string MetadataStart = "\n## Report metadata\n\n```yaml\n";

    /// <summary>
    /// A rough number of LLM tokens for a text of <paramref name="utf8Bytes"/> bytes: about
    /// four bytes per token for code and English (the same estimate as the plan summary).
    /// </summary>
    public static long EstimateTokens(long utf8Bytes)
    {
        return Math.Max(1, utf8Bytes / 4);
    }

    /// <summary>
    /// Reads the number of files in a report (full + signatures + listed) from its metadata
    /// block. Returns null for a text that is not a report or whose block cannot be read, for
    /// example a report edited by hand.
    /// </summary>
    public static int? TryReadFileCount(string reportText)
    {
        ArgumentNullException.ThrowIfNull(reportText);
        if (!reportText.StartsWith(Marker, StringComparison.Ordinal))
        {
            return null;
        }

        // The prefix comes before the metadata; the block is the first one after it.
        var start = reportText.IndexOf(MetadataStart, Marker.Length, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        start += MetadataStart.Length;
        var end = reportText.IndexOf("\n```", start, StringComparison.Ordinal);
        if (end < 0)
        {
            return null;
        }

        int? full = null, signatures = null, listed = null;
        foreach (var line in reportText.AsSpan(start, end - start).ToString().Split('\n'))
        {
            full ??= ReadCount(line, "  full: ");
            signatures ??= ReadCount(line, "  signatures: ");
            listed ??= ReadCount(line, "  listed: ");
        }

        return full + signatures + listed;
    }

    private static int? ReadCount(string line, string key)
    {
        return line.StartsWith(key, StringComparison.Ordinal)
            && int.TryParse(line.AsSpan(key.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value)
                ? value
                : null;
    }
}
