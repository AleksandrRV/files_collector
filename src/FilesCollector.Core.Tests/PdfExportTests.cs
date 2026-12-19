using System.Buffers.Binary;
using System.Text;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Reporting;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Signatures;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.Pdf;
using FilesCollector.Infrastructure.Reporting;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>
/// The PDF export: the whole text is in the PDF as text (read back as a viewer copies it),
/// the font shrinks until the page limit holds, columns, the font subset, the file itself.
/// </summary>
public sealed class PdfExportTests : IDisposable
{
    private static readonly Lazy<TrueTypeFont> Font = new(() => new MonospaceFontLocator().GetFont());
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "pdf-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void The_text_is_copied_back_exactly_with_tabs_as_spaces()
    {
        const string text = "<!-- files-collector-report: 1 -->\n# Отчёт\n\n\tTab\tstop|col\nEmoji 😀, euro €, “quotes”, Ёж\nbell\u0007end\n";

        var (pdf, layout) = Write(text, maxPages: 50);
        var lines = new PdfTestReader(pdf).ReadLines();

        layout.FontSize.Should().Be(PdfTextLayout.MaximumFontSize, "a short text keeps the largest size");
        layout.PageCount.Should().Be(1);
        lines.Should().Equal(
            "<!-- files-collector-report: 1 -->",
            "# Отчёт",
            string.Empty,
            "    Tab stop|col",
            "Emoji 😀, euro €, “quotes”, Ёж",
            "bell end");
    }

    [Fact]
    public void Long_lines_are_wrapped_without_losing_a_character()
    {
        var longLine = string.Concat(Enumerable.Range(0, 400).Select(index => (char)('a' + (index % 26))));
        var (pdf, layout) = Write("start\n" + longLine + "\nend\n", maxPages: 50);

        var lines = new PdfTestReader(pdf).ReadLines();

        lines.Should().HaveCount(2 + (int)Math.Ceiling(400.0 / layout.CharactersPerLine));
        lines.Skip(1).SkipLast(1).Should().OnlyContain(line => line.Length <= layout.CharactersPerLine);
        string.Concat(lines.Skip(1).SkipLast(1)).Should().Be(longLine);
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(20, false)]
    [InlineData(2, true)]
    [InlineData(5, true)]
    [InlineData(40, true)]
    public void A_long_text_shrinks_until_it_fits_the_page_limit(int maxPages, bool allowColumns)
    {
        var text = CreateCode(4000);
        var expected = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        var (pdf, layout) = Write(text, maxPages, allowColumns);
        var reader = new PdfTestReader(pdf);

        reader.PageCount.Should().Be(layout.PageCount).And.BeLessThanOrEqualTo(maxPages);
        reader.ReadLines().Should().Equal(expected, "every line of the text is in the PDF, in order, also across columns");
        layout.FontSize.Should().BeLessThan(PdfTextLayout.MaximumFontSize, "the text does not fit at the largest size");
        // A tenth of a point larger no longer fits, with any number of columns: the size is the largest possible.
        var advance = Math.Round(Font.Value.GetAdvanceWidth(Font.Value.GetGlyph('0')) * 1000.0 / Font.Value.UnitsPerEm) / 1000;
        foreach (var columns in Enumerable.Range(1, allowColumns ? PdfTextLayout.MaximumColumns : 1))
        {
            var larger = PdfTextLayout.Measure(expected.Select(line => line.Length), advance, layout.FontSize + 0.1, columns);
            (larger is null || larger.PageCount > maxPages).Should().BeTrue($"{layout.FontSize + 0.1} pt in {columns} column(s) must not fit");
        }
    }

    [Fact]
    public void Columns_keep_the_font_larger_for_short_lines()
    {
        var lengths = Enumerable.Repeat(70, 30_000).ToArray();

        var single = PdfTextLayout.Fit(lengths, 0.6, 50, allowColumns: false);
        var columns = PdfTextLayout.Fit(lengths, 0.6, 50, allowColumns: true);

        single.Columns.Should().Be(1);
        columns.Columns.Should().BeGreaterThan(1);
        columns.FontSize.Should().BeGreaterThan(single.FontSize * 2);
        columns.CharactersPerLine.Should().BeGreaterThanOrEqualTo(PdfTextLayout.MinimumColumnCharacters);
        columns.PageCount.Should().BeLessThanOrEqualTo(50);
        (columns.GetColumnX(columns.Columns - 1) + (columns.CharactersPerLine * 0.6 * columns.FontSize))
            .Should().BeLessThanOrEqualTo(PdfTextLayout.PageWidth - PdfTextLayout.Margin + 0.01, "the last column ends inside the margin");
    }

    [Fact]
    public void Columns_never_reach_into_the_margin_and_keep_a_gap()
    {
        var lengths = new[] { 100 };
        foreach (var advance in new[] { 0.5, 0.6, 0.602 })
        {
            for (var tenths = 10; tenths <= 100; tenths++)
            {
                for (var columns = 2; columns <= PdfTextLayout.MaximumColumns; columns++)
                {
                    if (PdfTextLayout.Measure(lengths, advance, tenths / 10.0, columns) is not { } layout)
                    {
                        continue;
                    }

                    var cell = advance * layout.FontSize;
                    var lastEnd = layout.GetColumnX(columns - 1) + (layout.CharactersPerLine * cell);
                    lastEnd.Should().BeLessThanOrEqualTo(PdfTextLayout.PageWidth - PdfTextLayout.Margin + 1e-6, $"{columns} columns at {layout.FontSize} pt");
                    (layout.GetColumnX(1) - layout.GetColumnX(0) - (layout.CharactersPerLine * cell))
                        .Should().BeApproximately(PdfTextLayout.ColumnGapCharacters * cell, 1e-6);
                }
            }
        }
    }

    [Fact]
    public void Columns_do_not_break_more_lines_than_one_column_would()
    {
        // Like code: most lines are short, but one in ten is 150 characters long.
        var lengths = Enumerable.Range(0, 40_000).Select(index => index % 10 == 0 ? 150 : 50).ToArray();

        var layout = PdfTextLayout.Fit(lengths, 0.6, 50, allowColumns: true);

        layout.Columns.Should().BeGreaterThan(1, "columns still pay off");
        layout.CharactersPerLine.Should().BeGreaterThanOrEqualTo(150, "a column holds 95% of the lines without wrapping");
        layout.LineCount.Should().Be(lengths.Length, "no line is wrapped");
        PdfTextLayout.Measure(lengths, 0.6, layout.FontSize, layout.Columns + 1).Should().BeNull("narrower columns would cut the long lines");
    }

    [Fact]
    public void A_text_that_fits_at_the_largest_size_uses_one_column()
    {
        var layout = PdfTextLayout.Fit(Enumerable.Repeat(80, 100), 0.6, 50, allowColumns: true);

        layout.FontSize.Should().Be(PdfTextLayout.MaximumFontSize);
        layout.Columns.Should().Be(1);
    }

    [Fact]
    public void A_text_too_large_for_the_limit_even_at_the_smallest_size_is_refused()
    {
        var fit = () => PdfTextLayout.Fit(Enumerable.Repeat(80, 1_000_000), 0.6, 2, allowColumns: true);

        fit.Should().Throw<PdfPageLimitException>()
            .Which.Should().Match<PdfPageLimitException>(exception => exception.MaxPages == 2 && exception.RequiredPages > 2 && exception.MinimumFontSize == PdfTextLayout.MinimumFontSize);
    }

    [Fact]
    public void An_empty_text_is_one_empty_page()
    {
        var (pdf, layout) = Write(string.Empty, maxPages: 3);

        layout.PageCount.Should().Be(1);
        new PdfTestReader(pdf).PageCount.Should().Be(1);
    }

    [Fact]
    public void The_file_is_well_formed_and_embeds_a_font_subset()
    {
        var (pdf, _) = Write(CreateCode(200), maxPages: 50);
        var reader = new PdfTestReader(pdf);

        Encoding.ASCII.GetString(pdf, 0, 9).Should().Be("%PDF-1.7\n");
        reader.Text.Should().EndWith("%%EOF\n");
        reader.CheckCrossReferences().Should().BeEmpty();
        reader.Text.Should().Contain("/Subtype /CIDFontType2").And.Contain("/FontFile2").And.Contain("/ToUnicode").And.MatchRegex(@"/BaseFont /[A-Z]{6}\+");
        reader.Text.Should().MatchRegex(@"/DW \d+ ", "an integer width: some viewers ignore anything else");
    }

    [Fact]
    public void Every_character_is_drawn_with_its_own_glyph_and_a_missing_one_with_the_empty_box()
    {
        var font = Font.Value;
        var (pdf, _) = Write("Hello, мир! 😀\uE000\n", maxPages: 1);
        var reader = new PdfTestReader(pdf);

        // Object 8 is the CIDToGIDMap: two bytes per character ID, from 0.
        var map = reader.Stream(8);
        var characterIds = reader.CharacterIds;
        characterIds.Should().HaveCount("Hello, мир! 😀\uE000".EnumerateRunes().Distinct().Count());
        foreach (var (id, text) in characterIds)
        {
            var glyph = (map[id * 2] << 8) | map[(id * 2) + 1];
            glyph.Should().Be(font.GetGlyph(char.ConvertToUtf32(text, 0)), $"the glyph of {text}");
        }

        font.HasGlyph('\uE000').Should().BeFalse("a private-use character makes the missing-glyph case");
    }

    /// <summary>Every suitable font of this computer (not only the first): fonts differ in how their glyphs are aligned.</summary>
    private const string UnalignedPrefix = "unaligned:";

    public static TheoryData<string> InstalledFonts()
    {
        var data = new TheoryData<string>();
        foreach (var path in new MonospaceFontLocator().Candidates.Where(File.Exists))
        {
            try
            {
                if (MonospaceFontLocator.IsSuitable(TrueTypeFont.Load(path)))
                {
                    data.Add(path);
                }

                if (data.Count == 1)
                {
                    // The same font with glyphs whose lengths are not multiples of 4.
                    data.Add(UnalignedPrefix + path);
                }
            }
            catch (InvalidDataException)
            {
                // Not a TrueType font: the locator skips it too.
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(InstalledFonts))]
    public void The_font_subset_is_a_valid_TrueType_file_much_smaller_than_the_font(string fontPath)
    {
        if (fontPath.StartsWith(UnalignedPrefix, StringComparison.Ordinal))
        {
            Directory.CreateDirectory(_testDirectory);
            var unaligned = CreateFontWithUnalignedGlyphs(File.ReadAllBytes(fontPath[UnalignedPrefix.Length..]));
            fontPath = Path.Combine(_testDirectory, "unaligned.ttf");
            File.WriteAllBytes(fontPath, unaligned);
            Enumerable.Range(0, 100).Should().Contain(glyph => GlyphData(unaligned, (ushort)glyph).Length % 4 != 0, "the case under test");
        }

        var font = TrueTypeFont.Load(fontPath);
        var original = File.ReadAllBytes(fontPath);
        var glyphs = "Hello, мир! {[(|)]} 0Oo".Select(character => font.GetGlyph(character)).ToArray();

        var subset = font.CreateSubset(glyphs);

        if (font.ForbidsSubsetting)
        {
            subset.Should().Equal(original, "a font that forbids subsetting is embedded whole");
            return;
        }

        subset.Length.Should().BeLessThan(original.Length / 3);
        BinaryPrimitives.ReadUInt32BigEndian(subset).Should().Be(0x00010000u);
        // checkSumAdjustment makes the checksum of the whole font 0xB1B0AFBA.
        Checksum(subset).Should().Be(0xB1B0AFBAu);
        var tables = Enumerable.Range(0, BinaryPrimitives.ReadUInt16BigEndian(subset.AsSpan(4)))
            .Select(index => Encoding.ASCII.GetString(subset, 12 + (index * 16), 4))
            .ToArray();
        tables.Should().Contain(["glyf", "head", "hhea", "hmtx", "loca", "maxp"]).And.BeInAscendingOrder(StringComparer.Ordinal);

        // Glyph IDs are kept: the outlines of the requested glyphs and of the missing-glyph box stay
        // byte for byte (each padded with zeros to a 4-byte boundary), the rest are empty.
        var kept = glyphs.Append((ushort)0).ToHashSet();
        foreach (var glyph in kept)
        {
            var source = GlyphData(original, glyph);
            var copy = GlyphData(subset, glyph);
            copy.Length.Should().Be((source.Length + 3) / 4 * 4, $"glyph {glyph} is kept, padded to 4 bytes");
            copy[..source.Length].Should().Equal(source, $"glyph {glyph} is copied unchanged");
            copy[source.Length..].All(value => value == 0).Should().BeTrue("the padding is zeros");
            (BinaryPrimitives.ReadUInt32BigEndian(LocaEntry(subset, glyph)) % 4).Should().Be(0u, "glyphs start on a 4-byte boundary");
        }

        var other = (ushort)Enumerable.Range(1, font.GlyphCount - 1).First(glyph => !kept.Contains((ushort)glyph) && GlyphData(original, (ushort)glyph).Length > 0);
        GlyphData(subset, other).Should().BeEmpty("a glyph the text does not use is dropped");

        // The same number of glyphs and the same widths (the PDF maps characters to glyphs itself, so no cmap is needed).
        BinaryPrimitives.ReadUInt16BigEndian(subset.AsSpan(TableOffset(subset, "maxp") + 4)).Should().Be((ushort)font.GlyphCount);
        Table(subset, "hmtx").Should().Equal(Table(original, "hmtx"));
        tables.Should().NotContain("cmap");
    }

    [Fact]
    public void The_chosen_font_is_monospaced_embeddable_and_covers_Cyrillic()
    {
        var font = Font.Value;

        MonospaceFontLocator.IsSuitable(font).Should().BeTrue();
        font.GetAdvanceWidth(font.GetGlyph('i')).Should().Be(font.GetAdvanceWidth(font.GetGlyph('Ж')));
        new MonospaceFontLocator([Path.Combine(_testDirectory, "missing.ttf"), font.FilePath]).GetFont().FilePath.Should().Be(font.FilePath);
        var none = () => new MonospaceFontLocator([Path.Combine(_testDirectory, "missing.ttf")]).GetFont();
        none.Should().Throw<FileNotFoundException>().WithMessage("*missing.ttf*");
    }

    [Fact]
    public void The_exporter_writes_the_report_as_a_pdf_in_the_outputs_folder()
    {
        var root = Path.Combine(_testDirectory, "project");
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, "Program.cs");
        File.WriteAllText(source, "// Привет\nclass Program { }\n");
        var plan = new CollectionPlan([new CollectionPlanItem(source, "Program.cs", CollectionMode.Full, new FileInfo(source).Length, null)], new Dictionary<string, int>());
        var appPaths = new AppPaths(Path.Combine(_testDirectory, "app", "FilesCollector.exe"), Path.Combine(_testDirectory, "local"));
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 19, 9, 0, 0, TimeSpan.FromHours(3)));
        var exporter = new PdfReportExporter(appPaths, clock, new MarkdownReportWriter(appPaths, clock, Array.Empty<ISignatureExtractor>()), new MonospaceFontLocator());
        var progress = new List<ReportGenerationProgress>();

        var result = exporter.Export(
            new ReportGenerationRequest(root, "Pdf", "None", string.Empty, false, true, plan, CreateManifest: true),
            new PdfExportOptions(50),
            new SynchronousProgress(progress.Add),
            CancellationToken.None);

        result.PdfPath.Should().Be(Path.Combine(appPaths.OutputsDirectory, "2026.12.19_09.00.00_Pdf.pdf"));
        Directory.GetFiles(appPaths.OutputsDirectory).Should().Equal(result.PdfPath);
        result.PageCount.Should().Be(1);
        result.FontSize.Should().Be(PdfTextLayout.MaximumFontSize);
        result.FileCount.Should().Be(1);
        result.FontName.Should().Be(Font.Value.PostScriptName);
        var lines = new PdfTestReader(File.ReadAllBytes(result.PdfPath)).ReadLines();
        lines.Should().StartWith(ReportFormat.Marker).And.Contain("// Привет").And.Contain("class Program { }");
        progress.Should().Contain(value => value.Stage == ExportStage.Pdf && value.CompletedFiles == 1 && value.TotalFiles == 1);

        var second = exporter.Export(new ReportGenerationRequest(root, "Pdf", "None", string.Empty, false, true, plan), new PdfExportOptions(50), null, CancellationToken.None);
        Path.GetFileName(second.PdfPath).Should().Be("2026.12.19_09.00.00_Pdf_01.pdf");
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private static (byte[] Pdf, PdfTextLayout Layout) Write(string text, int maxPages, bool allowColumns = true)
    {
        using var output = new MemoryStream();
        var layout = PdfTextDocumentWriter.Write(text, Font.Value, maxPages, allowColumns, "Test", new DateTimeOffset(2026, 12, 19, 9, 0, 0, TimeSpan.Zero), output);
        return (output.ToArray(), layout);
    }

    private static string CreateCode(int lineCount)
    {
        var builder = new StringBuilder();
        for (var index = 0; index < lineCount; index++)
        {
            builder.Append("line ").Append(index.ToString("D5", System.Globalization.CultureInfo.InvariantCulture))
                .Append(": public static void Method() => Console.WriteLine(\"Строка\");\n");
        }

        return builder.ToString();
    }

    /// <summary>The bytes of a glyph's outline in the glyf table, as the loca table gives them (short or long offsets).</summary>
    private static byte[] GlyphData(byte[] font, ushort glyph)
    {
        var glyf = TableOffset(font, "glyf");
        var longOffsets = BinaryPrimitives.ReadInt16BigEndian(font.AsSpan(TableOffset(font, "head") + 50)) == 1;
        var loca = TableOffset(font, "loca");
        int Offset(int index) => longOffsets
            ? (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(loca + (index * 4)))
            : 2 * BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(loca + (index * 2)));
        return font[(glyf + Offset(glyph))..(glyf + Offset(glyph + 1))];
    }

    /// <summary>
    /// A copy of a font whose glyphs are each two bytes longer (trailing zeros, which renderers
    /// ignore), so their lengths are not multiples of 4 — as in Consolas.
    /// </summary>
    private static byte[] CreateFontWithUnalignedGlyphs(byte[] font)
    {
        var count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        for (var index = 0; index < count; index++)
        {
            var entry = 12 + (index * 16);
            var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(entry + 8));
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(entry + 12));
            tables[Encoding.ASCII.GetString(font, entry, 4)] = font[offset..(offset + length)];
        }

        var glyphCount = BinaryPrimitives.ReadUInt16BigEndian(tables["maxp"].AsSpan(4));
        var glyf = new MemoryStream();
        var loca = new byte[(glyphCount + 1) * 4];
        for (var glyph = 0; glyph < glyphCount; glyph++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(glyph * 4), (uint)glyf.Length);
            var data = GlyphData(font, (ushort)glyph);
            if (data.Length > 0)
            {
                glyf.Write(data);
                glyf.Write([0, 0]);
            }
        }

        BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(glyphCount * 4), (uint)glyf.Length);
        tables["glyf"] = glyf.ToArray();
        tables["loca"] = loca;
        var head = tables["head"].ToArray();
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(50), 1);
        tables["head"] = head;

        var output = new MemoryStream();
        var header = new byte[12 + (tables.Count * 16)];
        BinaryPrimitives.WriteUInt32BigEndian(header, 0x00010000u);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), (ushort)tables.Count);
        output.Write(header);
        var tableIndex = 0;
        foreach (var (tag, data) in tables)
        {
            var entry = 12 + (tableIndex++ * 16);
            Encoding.ASCII.GetBytes(tag).CopyTo(header, entry);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(entry + 8), (uint)output.Length);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(entry + 12), (uint)data.Length);
            output.Write(data);
            while (output.Length % 4 != 0)
            {
                output.WriteByte(0);
            }
        }

        var result = output.ToArray();
        header.CopyTo(result, 0);
        return result;
    }

    /// <summary>The loca entry of a glyph in a font with long offsets (as every subset has).</summary>
    private static byte[] LocaEntry(byte[] font, ushort glyph)
    {
        var loca = TableOffset(font, "loca");
        return font[(loca + (glyph * 4))..(loca + (glyph * 4) + 4)];
    }

    private static byte[] Table(byte[] font, string tag)
    {
        var count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (var index = 0; index < count; index++)
        {
            var entry = 12 + (index * 16);
            if (Encoding.ASCII.GetString(font, entry, 4) == tag)
            {
                var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(entry + 8));
                return font[offset..(offset + (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(entry + 12)))];
            }
        }

        throw new InvalidDataException($"The font has no {tag} table.");
    }

    private static int TableOffset(byte[] font, string tag)
    {
        var count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (var index = 0; index < count; index++)
        {
            if (Encoding.ASCII.GetString(font, 12 + (index * 16), 4) == tag)
            {
                return (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(12 + (index * 16) + 8));
            }
        }

        throw new InvalidDataException($"The font has no {tag} table.");
    }

    private static uint Checksum(byte[] data)
    {
        uint sum = 0;
        for (var index = 0; index < data.Length; index += 4)
        {
            uint word = 0;
            for (var offset = 0; offset < 4; offset++)
            {
                word = (word << 8) | (index + offset < data.Length ? data[index + offset] : 0u);
            }

            sum = unchecked(sum + word);
        }

        return sum;
    }

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset Now { get; } = now;
    }

    private sealed class SynchronousProgress(Action<ReportGenerationProgress> report) : IProgress<ReportGenerationProgress>
    {
        public void Report(ReportGenerationProgress value) => report(value);
    }
}
