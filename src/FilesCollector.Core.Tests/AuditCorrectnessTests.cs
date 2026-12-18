using System.Text;
using System.Text.Json;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Reporting;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Signatures;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.FileSystem;
using FilesCollector.Infrastructure.Inventory;
using FilesCollector.Infrastructure.Reporting;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>
/// Step 5: the examples of audit items 7, 11 and 14–19 (report appendix A), each turned
/// into a test. Numbers in the test names refer to the audit items.
/// </summary>
public sealed class AuditCorrectnessTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    public AuditCorrectnessTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    // ---- 7. An unavailable file bypassed the exclusions ------------------------------

    [Fact]
    public void Item7_unavailable_files_in_excluded_places_stay_excluded()
    {
        // Appendix A.1: rule "secret" -> Excluded, pattern **/node_modules/**, hidden files off.
        var rules = new RuleSet();
        rules.SetRule("secret", PathRuleKind.Directory, CollectionMode.Excluded);
        var options = new ScanOptions { ExcludePatterns = ["**/node_modules/**"], IncludeHidden = false };
        var inventory = Snapshot(
            Unavailable(".hidden/locked.txt", isHidden: true),
            Unavailable("node_modules/a/locked.js"),
            Unavailable("secret/locked.key"),
            Unavailable("src/locked.cs"));

        var plan = new CollectionPlanner(new WindowsFileSystem()).CreatePlan(inventory, rules, [], options);

        Item(plan, ".hidden/locked.txt").Should().Be((CollectionMode.Excluded, "hidden_file"));
        Item(plan, "node_modules/a/locked.js").Should().Be((CollectionMode.Excluded, "excluded_pattern"));
        Item(plan, "secret/locked.key").Mode.Should().Be(CollectionMode.Excluded);
        // A file that is not excluded is still listed as unavailable.
        Item(plan, "src/locked.cs").Should().Be((CollectionMode.Listed, "file_unavailable"));
    }

    // ---- 14. File links were read with "Follow reparse points" off --------------------

    [Fact]
    public void Item14_file_links_are_recorded_by_the_inventory_and_listed_by_the_planner()
    {
        var root = Path.Combine(_testDirectory, "repo");
        var secret = WriteText(Path.Combine(_testDirectory, "outside", "id_rsa"), "PRIVATE KEY");
        WriteText(Path.Combine(root, "README.md"), "readme");
        if (!TryCreateFileLink(Path.Combine(root, "key.txt"), secret))
        {
            return;
        }

        var inventory = CreateInventoryStore().Refresh(root, null, false, null, CancellationToken.None);
        var planner = new CollectionPlanner(new WindowsFileSystem());
        var withoutLinks = planner.CreatePlan(inventory, new RuleSet(), [], new ScanOptions { FollowReparsePoints = false });
        var withLinks = planner.CreatePlan(inventory, new RuleSet(), [], new ScanOptions { FollowReparsePoints = true });

        inventory.Files.Single(file => file.RelativePath == "key.txt").IsReparsePoint.Should().BeTrue();
        inventory.Files.Single(file => file.RelativePath == "README.md").IsReparsePoint.Should().BeFalse();
        Item(withoutLinks, "key.txt").Should().Be((CollectionMode.Listed, ReasonCodes.FileLink));
        Item(withLinks, "key.txt").Mode.Should().Be(CollectionMode.Full);
    }

    [Fact]
    public void Item14_writer_does_not_read_a_file_link_unless_links_are_followed()
    {
        var root = Path.Combine(_testDirectory, "repo");
        var secret = WriteText(Path.Combine(_testDirectory, "outside", "id_rsa"), "PRIVATE KEY");
        var link = Path.Combine(root, "key.txt");
        Directory.CreateDirectory(root);
        if (!TryCreateFileLink(link, secret))
        {
            return;
        }

        // The plan was made before the file became a link: the writer checks again.
        var plan = Plan(new CollectionPlanItem(link, "key.txt", CollectionMode.Full, 11, null));

        var (report, manifest, _) = WriteReport(root, plan);
        var (followedReport, _, _) = WriteReport(root, plan, followReparsePoints: true);

        report.Should().NotContain("PRIVATE KEY");
        report.Should().Contain("reason: file_link");
        ManifestFile(manifest, "key.txt").GetProperty("Status").GetString().Should().Be("file_link");
        followedReport.Should().Contain("PRIVATE KEY");
    }

    // ---- 15. Paths differing only in case made the writer fail ------------------------

    [Fact]
    public void Item15_paths_that_differ_only_in_case_do_not_break_the_report()
    {
        // Appendix A.7: Readme.txt and README.txt. Case-sensitive folders exist on Windows
        // too (WSL, fsutil setCaseSensitiveInfo); here the two files live in different
        // folders so the test runs on any file system.
        var first = WriteText(Path.Combine(_testDirectory, "a", "Readme.txt"), "first readme");
        var second = WriteText(Path.Combine(_testDirectory, "b", "README.txt"), "second readme");
        var plan = Plan(
            new CollectionPlanItem(first, "Readme.txt", CollectionMode.Full, 12, null),
            new CollectionPlanItem(second, "README.txt", CollectionMode.Listed, 13, "size_limit"));

        var (report, manifest, result) = WriteReport(_testDirectory, plan);

        File.Exists(result.ReportPath!).Should().BeTrue();
        report.Should().Contain("first readme");
        report.Should().NotContain("second readme");
        ManifestFile(manifest, "Readme.txt").GetProperty("Mode").GetString().Should().Be("Full");
        ManifestFile(manifest, "README.txt").GetProperty("Mode").GetString().Should().Be("Listed");
        ManifestFile(manifest, "README.txt").GetProperty("Status").GetString().Should().Be("size_limit");
    }

    // ---- 16. A backtick in a file name broke the Markdown ---------------------------

    [Theory]
    [InlineData("we`ird.txt", "``we`ird.txt``")]
    [InlineData("`start.txt", "`` `start.txt ``")]
    [InlineData("end``.txt", "```end``.txt```")]
    [InlineData("plain.txt", "`plain.txt`")]
    public void Item16_backticks_in_file_names_produce_valid_code_spans(string fileName, string expectedCode)
    {
        // CommonMark: a backslash does not escape a backtick inside a code span, so the old
        // output `we\`ird.txt` ended the span early. A longer backtick fence is correct.
        var path = WriteText(Path.Combine(_testDirectory, "files", fileName), "content");
        var plan = Plan(new CollectionPlanItem(path, fileName, CollectionMode.Full, 7, null));

        var (report, _, _) = WriteReport(_testDirectory, plan);

        report.Should().Contain($"| 1 | {expectedCode} | Full | 7 | read |");
        report.Should().Contain($"### FILE 1 — {expectedCode}");
        report.Should().NotContain("\\`");
    }

    // ---- 17. The fallback encoding was always Windows-1251 ---------------------------

    private const string WesternText = "Café déjà vu — naïve façade";

    [Fact]
    public void Item17_western_text_is_decoded_with_the_chosen_code_page()
    {
        var bytes = Encoding.GetEncoding(1252).GetBytes(WesternText);

        var western = TextContentDecoder.Decode(bytes, LegacyTextEncodingResolver.GetEncoding(1252));
        var cyrillic = TextContentDecoder.Decode(bytes, LegacyTextEncodingResolver.GetEncoding(1251));

        western.Content.Should().Be(WesternText);
        western.EncodingName.Should().Be("windows-1252");
        // Appendix A.6: what the fixed Windows-1251 produced.
        cyrillic.Content.Should().Be("Cafй dйjа vu — naпve faзade");
    }

    [Fact]
    public void Item17_the_default_is_the_ansi_code_page_of_the_system()
    {
        var systemCodePage = LegacyTextEncodingResolver.SystemCodePage;

        systemCodePage.Should().BeGreaterThan(0).And.NotBe(65001, "UTF-8 is tried first, the fallback must be a legacy code page");
        LegacyTextEncodingResolver.GetEncoding(LegacyTextEncodings.SystemDefault).CodePage.Should().Be(systemCodePage);
        LegacyTextEncodingResolver.GetEncoding(12345).CodePage.Should().Be(systemCodePage, "an unsupported value falls back to the system");
    }

    [Fact]
    public void Item17_the_writer_uses_the_code_page_of_the_preset()
    {
        var path = Path.Combine(_testDirectory, "legacy", "notes.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Encoding.GetEncoding(1252).GetBytes(WesternText + "\r\n"));
        var plan = Plan(new CollectionPlanItem(path, "notes.txt", CollectionMode.Full, new FileInfo(path).Length, null));

        var (report, _, _) = WriteReport(_testDirectory, plan, legacyTextCodePage: 1252);

        report.Should().Contain(WesternText);
        report.Should().Contain("encoding: windows-1252");
    }

    [Fact]
    public void Item17_invalid_multibyte_text_is_binary_not_garbage()
    {
        // 0x81 0x20 is not a valid Shift_JIS pair; a strict decoder refuses it.
        byte[] bytes = [.. Encoding.ASCII.GetBytes("abc "), 0x81, 0x20, .. Encoding.ASCII.GetBytes(" def")];

        TextContentDecoder.Decode(bytes, LegacyTextEncodingResolver.GetEncoding(932)).Kind.Should().Be(TextContentKind.Binary);
    }

    [Fact]
    public void Item17_the_code_page_is_part_of_the_preset_export()
    {
        var preset = new Preset { Name = "Western", ScanOptions = new ScanOptions { LegacyTextCodePage = 1252 } };

        var json = PresetExportData.FromPreset(preset).Serialize();
        var imported = PresetExportData.Deserialize(json).ToPreset("Imported", _testDirectory);
        var oldFormat = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        oldFormat["scan"]!.AsObject().Remove("legacyTextCodePage");
        var withoutField = PresetExportData.Deserialize(oldFormat.ToJsonString()).ToPreset("Old", _testDirectory);

        json.Should().Contain("\"legacyTextCodePage\": 1252");
        imported.ScanOptions.LegacyTextCodePage.Should().Be(1252);
        withoutField.ScanOptions.LegacyTextCodePage.Should().Be(LegacyTextEncodings.SystemDefault, "presets saved before step 5 use the system code page");
    }

    [Fact]
    public void Item17_an_unsupported_code_page_is_rejected_on_import()
    {
        var document = System.Text.Json.Nodes.JsonNode.Parse(PresetExportData.FromPreset(new Preset { Name = "Bad" }).Serialize())!;
        document["scan"]!["legacyTextCodePage"] = 65001;

        var import = () => PresetExportData.Deserialize(document.ToJsonString());

        import.Should().Throw<InvalidDataException>().Which.Message.Should().Contain("$.scan.legacyTextCodePage");
    }

    // ---- 18. A subfolder of the program could be chosen as the root ------------------

    [Fact]
    public void Item18_program_folders_inside_the_root_are_not_inventoried()
    {
        // The normal mode with the user profile as the root: the program and its data
        // (cache, logs, presets) both lie inside it.
        var profile = Path.Combine(_testDirectory, "profile");
        var paths = new AppPaths(Path.Combine(profile, "Downloads", "files-collector", "FilesCollector.exe"), Path.Combine(profile, "AppData", "Local"));
        WriteText(Path.Combine(paths.OutputsDirectory, "2026.12.01_report.md"), "an earlier report");
        WriteText(Path.Combine(paths.LogsDirectory, "files-collector-2026-12-16.log"), "log");
        WriteText(Path.Combine(paths.PresetsDirectory, "preset.json"), "{}");
        WriteText(Path.Combine(profile, "source", "Program.cs"), "class Program { }");
        var provider = new ScanRootProvider(paths);

        var inventory = new JsonFileInventoryStore(paths, new WindowsFileSystem())
            .Refresh(profile, provider.GetExcludedDirectories(profile), false, null, CancellationToken.None);

        inventory.Files.Select(file => file.RelativePath).Should().Equal("source/Program.cs");
    }

    // ---- 19. Sizes in the index and in the manifest differed --------------------------

    [Fact]
    public void Item19_index_metadata_and_manifest_show_the_same_actual_size()
    {
        var path = WriteText(Path.Combine(_testDirectory, "src", "app.txt"), "changed after the inventory");
        // The inventory saw 5 bytes; the file has 27 now.
        var plan = Plan(new CollectionPlanItem(path, "app.txt", CollectionMode.Full, 5, null));

        var (report, manifest, result) = WriteReport(_testDirectory, plan);

        report.Should().Contain("| 1 | `app.txt` | Full | 27 | read |");
        report.Should().Contain("bytes: 27");
        ManifestFile(manifest, "app.txt").GetProperty("SizeBytes").GetInt64().Should().Be(27);
        result.Files.Single().SizeBytes.Should().Be(27);
    }

    [Fact]
    public void Item19_listed_files_show_the_inventory_size_everywhere()
    {
        var plan = Plan(new CollectionPlanItem(Path.Combine(_testDirectory, "big.iso"), "big.iso", CollectionMode.Listed, 4096, "size_limit"));

        var (report, manifest, _) = WriteReport(_testDirectory, plan);

        report.Should().Contain("| 1 | `big.iso` | Listed | 4096 | size_limit |");
        report.Should().Contain("bytes: 4096");
        ManifestFile(manifest, "big.iso").GetProperty("SizeBytes").GetInt64().Should().Be(4096);
    }

    // ---- 11. The size was not checked again before reading ---------------------------

    [Fact]
    public void Item11_a_file_that_grew_beyond_the_limit_is_listed_not_read()
    {
        var path = WriteText(Path.Combine(_testDirectory, "logs", "app.log"), new string('x', 500));
        // Planned as Full when it had 10 bytes; the limit is 100.
        var plan = Plan(new CollectionPlanItem(path, "app.log", CollectionMode.Full, 10, null));

        var (report, manifest, result) = WriteReport(_testDirectory, plan, maxFileSizeBytes: 100);

        report.Should().NotContain(new string('x', 100));
        report.Should().Contain("| 1 | `app.log` | Listed | 500 | size_limit |");
        ManifestFile(manifest, "app.log").GetProperty("Status").GetString().Should().Be("size_limit");
        result.ListedCount.Should().Be(1);
    }

    [Fact]
    public void Item11_a_file_exactly_at_the_limit_is_read()
    {
        var path = WriteText(Path.Combine(_testDirectory, "logs", "app.log"), new string('y', 100));
        var plan = Plan(new CollectionPlanItem(path, "app.log", CollectionMode.Full, 100, null));

        var (report, _, result) = WriteReport(_testDirectory, plan, maxFileSizeBytes: 100);

        report.Should().Contain(new string('y', 100));
        result.FullCount.Should().Be(1);
    }

    [Fact]
    public void Item11_a_file_open_for_writing_by_another_program_can_still_be_read()
    {
        var path = WriteText(Path.Combine(_testDirectory, "logs", "live.log"), "first line\n");
        using var writer = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        var plan = Plan(new CollectionPlanItem(path, "live.log", CollectionMode.Full, 11, null));

        var (report, _, _) = WriteReport(_testDirectory, plan);

        report.Should().Contain("first line");
    }

    // ---- helpers ---------------------------------------------------------------------

    private (string Report, JsonDocument Manifest, ReportGenerationResult Result) WriteReport(
        string root,
        CollectionPlan plan,
        long maxFileSizeBytes = long.MaxValue,
        bool followReparsePoints = false,
        int legacyTextCodePage = LegacyTextEncodings.SystemDefault)
    {
        var outputRoot = Path.Combine(_testDirectory, "app-" + Guid.NewGuid().ToString("N"));
        var writer = new MarkdownReportWriter(
            new AppPaths(Path.Combine(outputRoot, "files-collector", "FilesCollector.exe"), outputRoot),
            new FixedClock(),
            Array.Empty<ISignatureExtractor>());
        var request = new ReportGenerationRequest(root, "Audit", "None", string.Empty, false, true, plan, maxFileSizeBytes, followReparsePoints, legacyTextCodePage, CreateManifest: true);
        var result = writer.Write(request, null, CancellationToken.None);
        return (File.ReadAllText(result.ReportPath!), JsonDocument.Parse(File.ReadAllText(result.ManifestPath!)), result);
    }

    private static JsonElement ManifestFile(JsonDocument manifest, string relativePath)
    {
        return manifest.RootElement.GetProperty("Files").EnumerateArray()
            .Single(file => file.GetProperty("RelativePath").GetString() == relativePath);
    }

    private static CollectionPlan Plan(params CollectionPlanItem[] items)
    {
        return new CollectionPlan(items, new Dictionary<string, int>());
    }

    private static (CollectionMode Mode, string? Reason) Item(CollectionPlan plan, string relativePath)
    {
        var item = plan.Items.Single(candidate => candidate.RelativePath == relativePath);
        return (item.Mode, item.Reason);
    }

    private FileInventorySnapshot Snapshot(params FileInventoryEntry[] files)
    {
        return new FileInventorySnapshot { RootPath = _testDirectory, Files = [.. files] };
    }

    private FileInventoryEntry Unavailable(string relativePath, bool isHidden = false)
    {
        return new FileInventoryEntry(
            Path.Combine(_testDirectory, relativePath),
            relativePath,
            Path.GetExtension(relativePath),
            null,
            isHidden,
            false,
            false,
            "Access to the path is denied.");
    }

    private JsonFileInventoryStore CreateInventoryStore()
    {
        var paths = new AppPaths(Path.Combine(_testDirectory, "files-collector", "FilesCollector.exe"), Path.Combine(_testDirectory, "local"));
        return new JsonFileInventoryStore(paths, new WindowsFileSystem());
    }

    private static string WriteText(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>Creating links needs Developer Mode or elevation on Windows; without it the test returns early.</summary>
    private static bool TryCreateFileLink(string linkPath, string targetPath)
    {
        try
        {
            File.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset Now { get; } = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);
    }
}
