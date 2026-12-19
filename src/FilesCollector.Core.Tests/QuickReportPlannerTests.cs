using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FilesCollector.Infrastructure.FileSystem;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>The quick report: reading the lines, what each names, and the plan they make.</summary>
public sealed class QuickReportPlannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "quick-" + Guid.NewGuid().ToString("N"), "project");
    private readonly List<FileInventoryEntry> _inventory = [];

    public QuickReportPlannerTests()
    {
        Directory.CreateDirectory(_root);
        AddFile("src/App.cs", "class App { }\n");
        AddFile("src/Data/schema.json", "{}\n");
        AddFile("src/Data/notes.log", "log\n");
        AddFile("src/.env", "SECRET=1\n", isHidden: true);
        AddFile("src/bin/App.dll", "MZ");
        AddFile("docs/guide.md", "# Guide\n");
        AddFile("README.md", "# Demo\n");
    }

    [Fact]
    public void Empty_lines_and_comments_are_skipped_and_paths_are_cleaned_up()
    {
        var lines = QuickReportPlanner.ParseLines("src/App.cs\r\n\r\n   # a comment\r\n  \"docs\\guide.md\"  \n'./src/Data/'\n.\\.\\README.md\n\t\n#");

        lines.Should().Equal(
            new QuickReportPathLine(1, "src/App.cs", "src/App.cs"),
            new QuickReportPathLine(4, "\"docs\\guide.md\"", "docs/guide.md"),
            new QuickReportPathLine(5, "'./src/Data/'", "src/Data/"),
            new QuickReportPathLine(6, ".\\.\\README.md", "README.md"));
    }

    [Fact]
    public void Each_line_names_a_file_a_folder_or_says_why_it_names_nothing()
    {
        var outside = Path.Combine(Path.GetDirectoryName(_root)!, "other.txt");
        var programFolder = Path.Combine(_root, "files-collector");
        Directory.CreateDirectory(programFolder);

        var result = Build(string.Join('\n',
            "src/App.cs",
            Path.Combine(_root, "docs", "guide.md"),
            "src\\Data\\",
            "/README.md",
            ".",
            outside,
            "../other.txt",
            "src/missing.cs",
            "src/*.cs",
            "files-collector/outputs/report.md",
            "SRC/app.CS"),
            excludedDirectories: [programFolder]);

        result.Lines.Select(line => (line.LineNumber, line.Status, line.RelativePath)).Should().Equal(
            (1, QuickReportLineStatus.File, "src/App.cs"),
            (2, QuickReportLineStatus.File, "docs/guide.md"),
            (3, QuickReportLineStatus.Folder, "src/Data"),
            (4, QuickReportLineStatus.File, "README.md"),
            (5, QuickReportLineStatus.Folder, ""),
            (6, QuickReportLineStatus.OutsideRoot, null),
            (7, QuickReportLineStatus.OutsideRoot, null),
            (8, QuickReportLineStatus.NotFound, "src/missing.cs"),
            (9, QuickReportLineStatus.InvalidPath, null),
            (10, QuickReportLineStatus.ProgramFolder, "files-collector/outputs/report.md"),
            (11, QuickReportLineStatus.Duplicate, "src/App.cs"));
        result.Lines[10].DuplicateOfLine.Should().Be(1);
        result.Lines.Where(line => line.IsError).Select(line => line.LineNumber).Should().Equal(6, 7, 8, 9, 10);
        result.HasErrors.Should().BeTrue();
        result.HasItems.Should().BeTrue();
    }

    [Fact]
    public void A_listed_file_is_taken_whatever_the_filters_say()
    {
        var options = Options(CollectionMode.Full, applyFilters: true) with
        {
            ScanOptions = new ScanOptions { ExcludePatterns = ["**/*.log"], IncludeAllExtensions = false },
            ExtensionRules = [new ExtensionRule(".cs", true, CollectionMode.Listed)],
            GitIgnore = GitIgnoreFilter.Create(Path.Combine(_root, ".gitignore"), _root, ["*.md"])
        };

        var result = Build("src/.env\nsrc/Data/notes.log\nsrc/App.cs\ndocs/guide.md", options);

        result.Plan.Items.Select(item => (item.RelativePath, item.Mode)).Should().Equal(
            ("docs/guide.md", CollectionMode.Full),
            ("src/.env", CollectionMode.Full),
            ("src/App.cs", CollectionMode.Full),
            ("src/Data/notes.log", CollectionMode.Full));
        result.Lines.Should().OnlyContain(line => line.Status == QuickReportLineStatus.File && line.IncludedFiles == 1 && line.Mode == CollectionMode.Full);
    }

    [Fact]
    public void With_the_filters_a_folder_gives_only_what_the_preset_would_collect()
    {
        var options = Options(CollectionMode.Signatures, applyFilters: true) with
        {
            ScanOptions = new ScanOptions { ExcludePatterns = ["**/bin/**"] },
            ExtensionRules = [new ExtensionRule(".json", true, CollectionMode.Listed), new ExtensionRule(".log", true, CollectionMode.Excluded)]
        };

        var result = Build("src", options);

        var folder = result.Lines.Should().ContainSingle().Which;
        folder.Status.Should().Be(QuickReportLineStatus.Folder);
        // App.cs and schema.json; .env (hidden), bin (pattern) and notes.log (excluded extension) are left out.
        folder.IncludedFiles.Should().Be(2);
        folder.LeftOutFiles.Should().Be(3);
        folder.IncludedBytes.Should().Be("class App { }\n".Length + "{}\n".Length);
        result.Plan.Items.Where(item => item.Mode != CollectionMode.Excluded).Select(item => (item.RelativePath, item.Mode)).Should().Equal(
            ("src/App.cs", CollectionMode.Signatures),
            ("src/Data/schema.json", CollectionMode.Signatures));
        result.Plan.Items.Single(item => item.RelativePath == "src/.env").Reason.Should().Be(ReasonCodes.HiddenFile);
    }

    [Fact]
    public void Gitignored_files_of_a_folder_are_left_out_with_the_filters_only()
    {
        var gitIgnore = GitIgnoreFilter.Create(Path.Combine(_root, ".gitignore"), _root, ["*.log", "bin/"]);

        var filtered = Build("src/Data/", Options(CollectionMode.Full, applyFilters: true) with { GitIgnore = gitIgnore });
        var open = Build("src/Data/", Options(CollectionMode.Full, applyFilters: false) with { GitIgnore = gitIgnore });

        filtered.Plan.Items.Select(item => item.RelativePath).Should().Equal("src/Data/schema.json");
        filtered.Lines[0].LeftOutFiles.Should().Be(1);
        open.Plan.Items.Select(item => item.RelativePath).Should().Equal("src/Data/notes.log", "src/Data/schema.json");
        open.Lines[0].LeftOutFiles.Should().Be(0);
    }

    [Fact]
    public void Without_the_filters_a_folder_gives_every_file_with_the_chosen_mode()
    {
        var result = Build("src", Options(CollectionMode.Signatures, applyFilters: false) with
        {
            ScanOptions = new ScanOptions { ExcludePatterns = ["**/bin/**"] }
        });

        result.Plan.Items.Select(item => item.RelativePath).Should().Equal("src/.env", "src/App.cs", "src/bin/App.dll", "src/Data/notes.log", "src/Data/schema.json");
        result.Plan.Items.Single(item => item.RelativePath == "src/bin/App.dll").Mode.Should().Be(CollectionMode.Listed, "a binary file is listed, as in every report");
        result.Plan.Items.Where(item => item.RelativePath != "src/bin/App.dll").Should().OnlyContain(item => item.Mode == CollectionMode.Signatures);
        result.Lines[0].LeftOutFiles.Should().Be(0);
    }

    [Fact]
    public void A_file_named_and_inside_a_named_folder_is_in_the_plan_once_and_the_size_limit_holds()
    {
        var options = Options(CollectionMode.Full, applyFilters: true) with { ScanOptions = new ScanOptions { MaxFileSizeBytes = 5 } };

        var result = Build("src/App.cs\nsrc/", options);

        result.Plan.Items.Select(item => item.RelativePath).Should().OnlyHaveUniqueItems().And.Contain("src/App.cs");
        var app = result.Lines[0];
        app.Mode.Should().Be(CollectionMode.Listed);
        app.Reason.Should().Be(ReasonCodes.SizeLimit);
        app.IncludedFiles.Should().Be(1, "a listed file is in the report, without its content");
    }

    [Fact]
    public void What_the_inventory_does_not_hold_is_looked_up_on_disk()
    {
        File.WriteAllText(Path.Combine(_root, "new.txt"), "created after the inventory");
        Directory.CreateDirectory(Path.Combine(_root, "empty"));
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        File.WriteAllText(Path.Combine(_root, ".git", "config"), "[core]");

        var result = Build("new.txt\nempty/\n.git/config");

        result.Lines.Select(line => line.Status).Should().Equal(QuickReportLineStatus.File, QuickReportLineStatus.Folder, QuickReportLineStatus.File);
        result.Lines[0].IncludedFiles.Should().Be(1);
        result.Lines[1].IncludedFiles.Should().Be(0);
        result.Lines[2].Mode.Should().Be(CollectionMode.Excluded, "version-control metadata never goes into a report");
        result.Lines[2].Reason.Should().Be(ReasonCodes.VcsMetadata);
        result.Plan.Items.Single(item => item.RelativePath == "new.txt").SizeBytes.Should().Be("created after the inventory".Length);
    }

    [Fact]
    public void A_folder_line_and_a_file_line_with_the_same_path_are_not_duplicates_of_each_other()
    {
        var result = Build("src\nsrc/\n./src\nREADME.md\nreadme.md");

        result.Lines.Select(line => (line.Status, line.DuplicateOfLine)).Should().Equal(
            (QuickReportLineStatus.Folder, (int?)null),
            (QuickReportLineStatus.Duplicate, 1),
            (QuickReportLineStatus.Duplicate, 1),
            (QuickReportLineStatus.File, null),
            (QuickReportLineStatus.Duplicate, 4));
        result.HasErrors.Should().BeFalse("a repeated line is harmless");
    }

    [Fact]
    public void Text_without_paths_gives_an_empty_plan()
    {
        var result = Build("# only a comment\n\n");

        result.Lines.Should().BeEmpty();
        result.Plan.Items.Should().BeEmpty();
        result.HasItems.Should().BeFalse();
        result.HasErrors.Should().BeFalse();
    }

    public void Dispose()
    {
        var directory = Path.GetDirectoryName(_root)!;
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, true);
        }
    }

    private QuickReportResult Build(string text, QuickReportOptions? options = null, IReadOnlyCollection<string>? excludedDirectories = null)
    {
        var fileSystem = new WindowsFileSystem();
        var planner = new QuickReportPlanner(new CollectionPlanner(fileSystem), fileSystem);
        var inventory = new FileInventorySnapshot { RootPath = _root, Files = [.. _inventory] };
        return planner.Build(text, _root, inventory, excludedDirectories ?? [], options ?? Options(CollectionMode.Full, applyFilters: true));
    }

    private static QuickReportOptions Options(CollectionMode mode, bool applyFilters)
    {
        return new QuickReportOptions(mode, applyFilters, new ScanOptions(), []);
    }

    private void AddFile(string relativePath, string content, bool isHidden = false)
    {
        var fullPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
        _inventory.Add(new FileInventoryEntry(fullPath, relativePath, FileExtensions.FromFileName(Path.GetFileName(relativePath)), content.Length, isHidden, false, true, null));
    }
}
