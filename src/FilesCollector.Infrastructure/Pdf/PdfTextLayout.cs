using FilesCollector.Core.Reporting;

namespace FilesCollector.Infrastructure.Pdf;

/// <summary>
/// Fits monospaced text into a number of pages: the largest font size (in steps of 0.1 pt,
/// from <see cref="MaximumFontSize"/> down to <see cref="MinimumFontSize"/>) at which the
/// text, with long lines wrapped, takes no more pages than allowed.
/// </summary>
/// <remarks>
/// <para>
/// Lines are wrapped at the right edge character by character, so every character of the
/// text stays in the PDF in its order. A smaller font gives more characters per line and
/// more lines per page, so the number of pages only grows with the size; the size is found
/// by a binary search over the line lengths (not the text), which takes microseconds even
/// for a report of many megabytes.
/// </para>
/// <para>
/// When columns are allowed and the text would get small, the page is split into columns
/// of at least <see cref="MinimumColumnCharacters"/> characters, and at least as wide as
/// <see cref="UnwrappedLineShare"/> of the lines (so columns never break many more lines
/// than one column would, which would spoil the copied text): short lines of code then
/// use the width of the page instead of leaving most of it empty, and the font stays
/// larger. Columns are filled top to bottom, left to right, so the text keeps its order
/// when it is copied. The layout with the largest font wins; with equal fonts, fewer columns.
/// </para>
/// </remarks>
public sealed class PdfTextLayout
{
    /// <summary>A4 portrait, in points (1/72 inch).</summary>
    public const double PageWidth = 595.28;

    public const double PageHeight = 841.89;

    /// <summary>The margin on every side: 1/2 inch.</summary>
    public const double Margin = 36;

    /// <summary>Line spacing as a multiple of the font size.</summary>
    public const double LineSpacing = 1.2;

    /// <summary>The size used when the text fits anyway: comfortable for reading on screen and on paper.</summary>
    public const double MaximumFontSize = 10;

    /// <summary>The smallest size: still text (it can be copied and searched, and zoomed in), if hard to read.</summary>
    public const double MinimumFontSize = 1;

    public const int MaximumColumns = 8;

    /// <summary>A column narrower than this would cut most lines of code.</summary>
    public const int MinimumColumnCharacters = 60;

    /// <summary>The share of the lines a column must hold without wrapping (the rest may wrap, as in one column).</summary>
    public const double UnwrappedLineShare = 0.95;

    /// <summary>The space between columns, in character widths.</summary>
    public const int ColumnGapCharacters = 3;

    private readonly double _advanceWidth;

    private PdfTextLayout(double fontSize, double advanceWidth, int columns, int charactersPerLine, int linesPerColumn, long lineCount)
    {
        FontSize = fontSize;
        _advanceWidth = advanceWidth;
        Columns = columns;
        CharactersPerLine = charactersPerLine;
        LinesPerColumn = linesPerColumn;
        LineCount = lineCount;
    }

    public double FontSize { get; }

    /// <summary>Columns per page (1 unless the text would otherwise get small).</summary>
    public int Columns { get; }

    /// <summary>Characters per line of a column.</summary>
    public int CharactersPerLine { get; }

    public int LinesPerColumn { get; }

    public int LinesPerPage => LinesPerColumn * Columns;

    /// <summary>Lines after wrapping.</summary>
    public long LineCount { get; }

    public int PageCount => (int)Math.Max(1, (LineCount + LinesPerPage - 1) / LinesPerPage);

    public double LineHeight => FontSize * LineSpacing;

    /// <summary>The left edge of a column, in points.</summary>
    public double GetColumnX(int column)
    {
        return Margin + (column * (CharactersPerLine + ColumnGapCharacters) * _advanceWidth * FontSize);
    }

    /// <summary>The layout for text whose lines have the given lengths (in characters).</summary>
    /// <param name="lineLengths">The length of every line of the text.</param>
    /// <param name="advanceWidth">The width of a character as a fraction of the font size (0.6 for most monospaced fonts).</param>
    /// <param name="maxPages">The most pages allowed.</param>
    /// <param name="allowColumns">Whether a page may be split into columns.</param>
    /// <exception cref="PdfPageLimitException">The text does not fit even at <see cref="MinimumFontSize"/>.</exception>
    public static PdfTextLayout Fit(IEnumerable<int> lineLengths, double advanceWidth, int maxPages, bool allowColumns = false)
    {
        ArgumentNullException.ThrowIfNull(lineLengths);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(advanceWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPages);

        var histogram = CreateHistogram(lineLengths);
        PdfTextLayout? best = null;
        for (var columns = 1; columns <= (allowColumns ? MaximumColumns : 1); columns++)
        {
            var candidate = FitColumns(columns, advanceWidth, maxPages, histogram);
            if (candidate is not null && (best is null || candidate.FontSize > best.FontSize))
            {
                best = candidate;
            }

            if (best?.FontSize >= MaximumFontSize)
            {
                break;
            }
        }

        return best ?? throw new PdfPageLimitException(maxPages, Create(MinimumFontSize, advanceWidth, 1, histogram, 0)!.PageCount, MinimumFontSize);
    }

    /// <summary>The layout of the text at one font size and number of columns; null when the columns would be too narrow.</summary>
    public static PdfTextLayout? Measure(IEnumerable<int> lineLengths, double advanceWidth, double fontSize, int columns)
    {
        ArgumentNullException.ThrowIfNull(lineLengths);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(advanceWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fontSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        var histogram = CreateHistogram(lineLengths);
        return Create(fontSize, advanceWidth, columns, histogram, GetMinimumColumnCharacters(histogram));
    }

    /// <summary>
    /// The narrowest column allowed: <see cref="MinimumColumnCharacters"/>, or the length that
    /// <see cref="UnwrappedLineShare"/> of the lines do not exceed, whichever is larger.
    /// </summary>
    private static int GetMinimumColumnCharacters((int Length, long Count)[] histogram)
    {
        var total = histogram.Sum(item => item.Count);
        var needed = (long)Math.Ceiling(total * UnwrappedLineShare);
        long covered = 0;
        foreach (var (length, count) in histogram.OrderBy(item => item.Length))
        {
            covered += count;
            if (covered >= needed)
            {
                return Math.Max(MinimumColumnCharacters, length);
            }
        }

        return MinimumColumnCharacters;
    }

    /// <summary>Lines of equal length wrap alike: the layout works on the distinct lengths. An empty text is one empty line.</summary>
    private static (int Length, long Count)[] CreateHistogram(IEnumerable<int> lineLengths)
    {
        var histogram = lineLengths
            .GroupBy(length => length)
            .Select(group => (Length: group.Key, Count: (long)group.Count()))
            .ToArray();
        return histogram.Length == 0 ? [(0, 1)] : histogram;
    }

    /// <summary>Splits a line into the pieces that fill the lines of a column (at least one, even for an empty line).</summary>
    public IEnumerable<ReadOnlyMemory<int>> Wrap(ReadOnlyMemory<int> line)
    {
        if (line.Length <= CharactersPerLine)
        {
            yield return line;
            yield break;
        }

        for (var start = 0; start < line.Length; start += CharactersPerLine)
        {
            yield return line.Slice(start, Math.Min(CharactersPerLine, line.Length - start));
        }
    }

    /// <summary>The largest tenth of a point at which the text fits in <paramref name="columns"/> columns; null when none does.</summary>
    private static PdfTextLayout? FitColumns(int columns, double advanceWidth, int maxPages, (int Length, long Count)[] histogram)
    {
        int low = (int)Math.Round(MinimumFontSize * 10), high = (int)Math.Round(MaximumFontSize * 10);
        var minimumColumnCharacters = GetMinimumColumnCharacters(histogram);
        bool Fits(int tenths) => Create(tenths / 10.0, advanceWidth, columns, histogram, minimumColumnCharacters) is { } layout && layout.PageCount <= maxPages;
        if (!Fits(low))
        {
            return null;
        }

        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (Fits(middle))
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return Create(low / 10.0, advanceWidth, columns, histogram, minimumColumnCharacters);
    }

    /// <summary>The layout at one size; null when the columns would be too narrow.</summary>
    private static PdfTextLayout? Create(double fontSize, double advanceWidth, int columns, (int Length, long Count)[] histogram, int minimumColumnCharacters)
    {
        var cell = fontSize * advanceWidth;
        var totalCharacters = (int)Math.Floor((PageWidth - (2 * Margin)) / cell);
        var charactersPerLine = Math.Max(1, (totalCharacters - ((columns - 1) * ColumnGapCharacters)) / columns);
        if (columns > 1 && charactersPerLine < minimumColumnCharacters)
        {
            return null;
        }

        var linesPerColumn = Math.Max(1, (int)Math.Floor((PageHeight - (2 * Margin)) / (fontSize * LineSpacing)));
        long lines = 0;
        foreach (var (length, count) in histogram)
        {
            lines += count * Math.Max(1, (length + charactersPerLine - 1) / charactersPerLine);
        }

        return new PdfTextLayout(fontSize, advanceWidth, columns, charactersPerLine, linesPerColumn, lines);
    }
}
