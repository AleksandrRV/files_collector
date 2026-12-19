using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;

namespace FilesCollector.Infrastructure.Pdf;

/// <summary>
/// Writes plain text as a PDF of monospaced text that can be selected, copied and searched:
/// the text is real text in an embedded TrueType font, not a picture.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>The font is embedded as a subset (only the glyphs in use) and addressed through
/// character IDs of its own: each distinct character gets one, and a <c>ToUnicode</c> map
/// gives every ID its Unicode value. Copying therefore returns the exact characters, even
/// those the font draws as a missing-glyph box (for example emoji in Consolas).</item>
/// <item>Every character advances by the same width (<c>/DW</c>), so columns stay aligned.</item>
/// <item>Tabs become spaces up to the next multiple of four columns; other control
/// characters become spaces; a broken surrogate becomes U+FFFD.</item>
/// <item>Page contents are compressed and written page by page; only one page is in memory.</item>
/// </list>
/// </remarks>
public static class PdfTextDocumentWriter
{
    private const int TabWidth = 4;
    private const int CatalogObject = 1, PagesObject = 2, FontObject = 3, CidFontObject = 4, DescriptorObject = 5,
        FontFileObject = 6, ToUnicodeObject = 7, CidToGidObject = 8, InfoObject = 9, FirstPageObject = 10;

    /// <summary>Writes <paramref name="text"/> to <paramref name="output"/>, shrinking the font until it fits into <paramref name="maxPages"/>.</summary>
    /// <exception cref="Core.Reporting.PdfPageLimitException">The text does not fit even at the smallest size.</exception>
    public static PdfTextLayout Write(
        string text,
        TrueTypeFont font,
        int maxPages,
        bool allowColumns,
        string title,
        DateTimeOffset createdAt,
        Stream output,
        IProgress<(int Page, int PageCount)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(output);

        var lines = SplitLines(text);
        var advance = font.GetAdvanceWidth(font.GetGlyph('0')) is var width && width > 0 ? width : font.UnitsPerEm * 0.6;
        // The layout uses the width the PDF declares (whole thousandths of the font size).
        var layout = PdfTextLayout.Fit(lines.Select(line => CountCells(text, line)), Math.Round(advance * 1000 / font.UnitsPerEm) / 1000, maxPages, allowColumns);

        var writer = new ObjectWriter(output);
        writer.WriteHeader();
        var characterIds = new Dictionary<int, ushort>();
        var pageObjects = new List<int>();
        var nextObject = FirstPageObject;
        var content = new StringBuilder();
        var column = 0;
        var linesInColumn = 0;
        var firstBaseline = Format(PdfTextLayout.PageHeight - PdfTextLayout.Margin - (layout.FontSize * font.Ascender / font.UnitsPerEm));

        void StartColumn()
        {
            content.Append("BT\n/F1 ").Append(Format(layout.FontSize)).Append(" Tf\n")
                .Append(Format(layout.LineHeight)).Append(" TL\n")
                .Append(Format(layout.GetColumnX(column))).Append(' ').Append(firstBaseline).Append(" Td\n");
            linesInColumn = 0;
        }

        void StartPage()
        {
            content.Clear();
            column = 0;
            StartColumn();
        }

        void FinishPage()
        {
            content.Append("ET\n");
            var pageObject = nextObject++;
            var contentObject = nextObject++;
            writer.WriteObject(pageObject, string.Create(CultureInfo.InvariantCulture,
                $"<< /Type /Page /Parent {PagesObject} 0 R /MediaBox [0 0 {Format(PdfTextLayout.PageWidth)} {Format(PdfTextLayout.PageHeight)}] /Resources << /Font << /F1 {FontObject} 0 R >> >> /Contents {contentObject} 0 R >>"));
            writer.WriteStream(contentObject, string.Empty, Encoding.ASCII.GetBytes(content.ToString()));
            pageObjects.Add(pageObject);
            progress?.Report((pageObjects.Count, layout.PageCount));
        }

        StartPage();
        var cells = new List<int>();
        foreach (var line in lines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            cells.Clear();
            AppendCells(text, line, cells);
            var codePoints = cells.ToArray();
            foreach (var piece in layout.Wrap(codePoints))
            {
                if (linesInColumn == layout.LinesPerColumn)
                {
                    // The next column, or the next page.
                    if (column + 1 < layout.Columns)
                    {
                        content.Append("ET\n");
                        column++;
                        StartColumn();
                    }
                    else
                    {
                        FinishPage();
                        StartPage();
                    }
                }

                if (linesInColumn > 0)
                {
                    content.Append("T*\n");
                }

                if (piece.Length > 0)
                {
                    content.Append('<');
                    foreach (var codePoint in piece.Span)
                    {
                        if (!characterIds.TryGetValue(codePoint, out var id))
                        {
                            if (characterIds.Count >= ushort.MaxValue - 1)
                            {
                                throw new InvalidDataException("The text uses more distinct characters than a PDF font can address.");
                            }

                            id = (ushort)(characterIds.Count + 1);
                            characterIds.Add(codePoint, id);
                        }

                        content.Append(id.ToString("X4", CultureInfo.InvariantCulture));
                    }

                    content.Append("> Tj\n");
                }

                linesInColumn++;
            }
        }

        FinishPage();
        WriteFont(writer, font, characterIds, advance);
        writer.WriteObject(PagesObject, $"<< /Type /Pages /Count {pageObjects.Count} /Kids [{string.Join(' ', pageObjects.Select(page => $"{page} 0 R"))}] >>");
        writer.WriteObject(CatalogObject, $"<< /Type /Catalog /Pages {PagesObject} 0 R /ViewerPreferences << /DisplayDocTitle true >> >>");
        writer.WriteObject(InfoObject, $"<< /Title {TextString(title)} /Producer {TextString("Files Collector")} /CreationDate {TextString(FormatDate(createdAt))} >>");
        writer.WriteTrailer(nextObject, CatalogObject, InfoObject, title + createdAt.ToString("O", CultureInfo.InvariantCulture));
        return layout;
    }

    private static void WriteFont(ObjectWriter writer, TrueTypeFont font, Dictionary<int, ushort> characterIds, double advance)
    {
        var glyphs = characterIds.Keys.Select(font.GetGlyph).ToArray();
        var subset = font.CreateSubset(glyphs);
        var scale = 1000.0 / font.UnitsPerEm;
        var tag = SubsetTag(characterIds.Keys);
        var fontName = $"{tag}+{font.PostScriptName}";
        var bbox = font.BoundingBox;
        // An integer, as the PDF specification requires (some readers ignore anything else).
        var widthInThousandths = (int)Math.Round(advance * scale);

        writer.WriteObject(FontObject,
            $"<< /Type /Font /Subtype /Type0 /BaseFont /{fontName} /Encoding /Identity-H /DescendantFonts [{CidFontObject} 0 R] /ToUnicode {ToUnicodeObject} 0 R >>");
        writer.WriteObject(CidFontObject,
            $"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /{fontName} /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> " +
            $"/FontDescriptor {DescriptorObject} 0 R /DW {widthInThousandths} /CIDToGIDMap {CidToGidObject} 0 R >>");
        writer.WriteObject(DescriptorObject,
            $"<< /Type /FontDescriptor /FontName /{fontName} /Flags 33 /FontBBox [{Format(bbox.XMin * scale)} {Format(bbox.YMin * scale)} {Format(bbox.XMax * scale)} {Format(bbox.YMax * scale)}] " +
            $"/ItalicAngle 0 /Ascent {Format(font.Ascender * scale)} /Descent {Format(font.Descender * scale)} /CapHeight {Format(font.CapHeight * scale)} /StemV 80 /FontFile2 {FontFileObject} 0 R >>");
        writer.WriteStream(FontFileObject, $"/Length1 {subset.Length}", subset);

        // CID → glyph: two bytes per CID, from CID 0.
        var map = new byte[(characterIds.Count + 1) * 2];
        foreach (var (codePoint, id) in characterIds)
        {
            var glyph = font.GetGlyph(codePoint);
            map[id * 2] = (byte)(glyph >> 8);
            map[(id * 2) + 1] = (byte)glyph;
        }

        writer.WriteStream(CidToGidObject, string.Empty, map);
        writer.WriteStream(ToUnicodeObject, string.Empty, Encoding.ASCII.GetBytes(CreateToUnicode(characterIds)));
    }

    /// <summary>The CMap that gives each character ID its Unicode value (UTF-16, so characters beyond the BMP too).</summary>
    private static string CreateToUnicode(Dictionary<int, ushort> characterIds)
    {
        var builder = new StringBuilder();
        builder.Append("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n")
            .Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n")
            .Append("/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n")
            .Append("1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
        foreach (var chunk in characterIds.OrderBy(pair => pair.Value).Chunk(100))
        {
            builder.Append(chunk.Length.ToString(CultureInfo.InvariantCulture)).Append(" beginbfchar\n");
            foreach (var (codePoint, id) in chunk)
            {
                builder.Append('<').Append(id.ToString("X4", CultureInfo.InvariantCulture)).Append("> <");
                foreach (var unit in char.ConvertFromUtf32(codePoint))
                {
                    builder.Append(((int)unit).ToString("X4", CultureInfo.InvariantCulture));
                }

                builder.Append(">\n");
            }

            builder.Append("endbfchar\n");
        }

        builder.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return builder.ToString();
    }

    /// <summary>The lines of the text as ranges (without the line breaks; no empty line after a final break).</summary>
    private static List<Range> SplitLines(string text)
    {
        var lines = new List<Range>();
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '\n')
            {
                var end = index > start && text[index - 1] == '\r' ? index - 1 : index;
                lines.Add(new Range(start, end));
                start = index + 1;
            }
        }

        if (start < text.Length)
        {
            lines.Add(new Range(start, text.Length));
        }

        return lines;
    }

    private static int CountCells(string text, Range line)
    {
        var cells = 0;
        var span = text.AsSpan(line);
        for (var index = 0; index < span.Length; index++)
        {
            if (span[index] == '\t')
            {
                cells += TabWidth - (cells % TabWidth);
            }
            else
            {
                if (char.IsHighSurrogate(span[index]) && index + 1 < span.Length && char.IsLowSurrogate(span[index + 1]))
                {
                    index++;
                }

                cells++;
            }
        }

        return cells;
    }

    /// <summary>The code points of a line as they are drawn (see the remarks of the class).</summary>
    private static void AppendCells(string text, Range line, List<int> cells)
    {
        var span = text.AsSpan(line);
        for (var index = 0; index < span.Length; index++)
        {
            var character = span[index];
            if (character == '\t')
            {
                var spaces = TabWidth - (cells.Count % TabWidth);
                for (var space = 0; space < spaces; space++)
                {
                    cells.Add(' ');
                }
            }
            else if (char.IsHighSurrogate(character) && index + 1 < span.Length && char.IsLowSurrogate(span[index + 1]))
            {
                cells.Add(char.ConvertToUtf32(character, span[++index]));
            }
            else if (char.IsSurrogate(character))
            {
                cells.Add(0xFFFD);
            }
            else
            {
                cells.Add(char.IsControl(character) ? ' ' : character);
            }
        }
    }

    /// <summary>Six capital letters derived from the characters in use (the subset prefix of the font name).</summary>
    private static string SubsetTag(IEnumerable<int> codePoints)
    {
        var hash = SHA256.HashData(codePoints.Order().SelectMany(BitConverter.GetBytes).ToArray());
        return new string(hash.Take(6).Select(value => (char)('A' + (value % 26))).ToArray());
    }

    private static string Format(double value)
    {
        return Math.Round(value, 3).ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static string FormatDate(DateTimeOffset value)
    {
        var offset = value.Offset;
        var sign = offset < TimeSpan.Zero ? '-' : '+';
        return string.Create(CultureInfo.InvariantCulture, $"D:{value:yyyyMMddHHmmss}{sign}{Math.Abs(offset.Hours):D2}'{Math.Abs(offset.Minutes):D2}'");
    }

    /// <summary>A PDF text string in UTF-16BE with a byte order mark, as a hex string.</summary>
    private static string TextString(string value)
    {
        return "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(value)) + ">";
    }

    /// <summary>Writes numbered objects and remembers their offsets for the cross-reference table.</summary>
    private sealed class ObjectWriter(Stream output)
    {
        private readonly Dictionary<int, long> _offsets = [];
        private long _position;

        public void WriteHeader()
        {
            // The second line marks the file as binary for transfer programs.
            WriteRaw("%PDF-1.7\n"u8);
            WriteRaw([(byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);
        }

        public void WriteObject(int number, string dictionary)
        {
            _offsets[number] = _position;
            WriteAscii($"{number} 0 obj\n{dictionary}\nendobj\n");
        }

        public void WriteStream(int number, string extraEntries, byte[] data)
        {
            byte[] compressed;
            using (var buffer = new MemoryStream())
            {
                using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
                {
                    zlib.Write(data);
                }

                compressed = buffer.ToArray();
            }

            _offsets[number] = _position;
            var extra = extraEntries.Length > 0 ? " " + extraEntries : string.Empty;
            WriteAscii($"{number} 0 obj\n<< /Length {compressed.Length} /Filter /FlateDecode{extra} >>\nstream\n");
            WriteRaw(compressed);
            WriteAscii("\nendstream\nendobj\n");
        }

        public void WriteTrailer(int objectCount, int root, int info, string identity)
        {
            var xref = _position;
            var builder = new StringBuilder();
            builder.Append(CultureInfo.InvariantCulture, $"xref\n0 {objectCount}\n0000000000 65535 f \n");
            for (var number = 1; number < objectCount; number++)
            {
                builder.Append(_offsets.TryGetValue(number, out var offset)
                    ? offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n"
                    : "0000000000 65535 f \n");
            }

            var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)).AsSpan(0, 16));
            builder.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objectCount} /Root {root} 0 R /Info {info} 0 R /ID [<{id}> <{id}>] >>\nstartxref\n{xref}\n%%EOF\n");
            WriteAscii(builder.ToString());
        }

        private void WriteAscii(string text) => WriteRaw(Encoding.ASCII.GetBytes(text));

        private void WriteRaw(ReadOnlySpan<byte> bytes)
        {
            output.Write(bytes);
            _position += bytes.Length;
        }
    }
}
