using System.Diagnostics;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Tests;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace FilesCollector.Presentation.Tests;

/// <summary>The index behind the search list: matching, tree order, folders, reuse of rows, speed.</summary>
public sealed class FileSearchIndexTests(ITestOutputHelper output)
{
    private const string Root = "/projects/demo";

    [Fact]
    public void Paths_match_by_any_part_with_or_without_case()
    {
        var index = Create("src/App.cs", "src/app.config", "docs/APP.md", "README.md");

        index.Find("app", matchCase: false, includeFolders: false).Select(item => item.RelativePath)
            .Should().Equal("docs/APP.md", "src/app.config", "src/App.cs");
        index.Find("App", matchCase: true, includeFolders: false).Select(item => item.RelativePath)
            .Should().Equal("src/App.cs");
        // The separator is part of the path.
        index.Find("c/a", matchCase: false, includeFolders: false).Select(item => item.RelativePath)
            .Should().Equal("src/app.config", "src/App.cs");
        index.Find(string.Empty, matchCase: false, includeFolders: true).Should().HaveCount(6, "four files and two folders");
    }

    [Fact]
    public void Folders_come_right_before_their_content_and_count_its_size()
    {
        var index = Create(("a/b/c.txt", 10), ("a/b.txt", 1), ("a.txt", 2), ("a/b/d/e.txt", 5), ("a/B2/x", null));

        index.Items.Select(item => item.RelativePath).Should().Equal("a", "a/b", "a/b/c.txt", "a/b/d", "a/b/d/e.txt", "a/b.txt", "a/B2", "a/B2/x", "a.txt");
        index.FileCount.Should().Be(5);
        index.FolderCount.Should().Be(4);
        Size(index, "a").Should().Be(16);
        Size(index, "a/b").Should().Be(15);
        Size(index, "a/b/d").Should().Be(5);
        Size(index, "a/B2").Should().Be(0, "a file of unknown size counts as 0");
        index.Items.Single(item => item.RelativePath == "a/b/d").FullPath.Should().Be(Path.Combine(Root, "a", "b", "d"));
        index.Items.Single(item => item.RelativePath == "a/b/d").Name.Should().Be("d");
    }

    [Theory]
    [InlineData("  src\\App ", "", "src/App")]
    [InlineData("/projects/demo/src/a.cs", "/projects/demo", "src/a.cs")]
    [InlineData("C:\\Work\\Demo\\src", "C:\\Work\\Demo", "src")]
    [InlineData("c:/work/demo/", "C:\\Work\\Demo\\", "")]
    [InlineData("/projects/demo-old/a", "/projects/demo", "/projects/demo-old/a")]
    public void The_query_uses_forward_slashes_and_drops_the_scan_root(string text, string root, string expected)
    {
        FileSearchIndex.NormalizeQuery(text, root).Should().Be(expected);
    }

    [Fact]
    public void A_plan_with_the_same_files_keeps_the_index_and_another_one_reuses_its_rows()
    {
        var plan = Plan(("a/x.cs", 1), ("a/y.cs", 2));
        var context = new Context();
        var index = FileSearchIndex.Create(plan, Root, context);

        index.HasSameFiles(Plan(("a/x.cs", 1), ("a/y.cs", 2))).Should().BeTrue("a rule change gives a plan with other modes only");
        index.HasSameFiles(Plan(("a/x.cs", 1), ("a/y.cs", 3))).Should().BeFalse("a size changed");
        index.HasSameFiles(Plan(("a/x.cs", 1))).Should().BeFalse("a file is gone");
        index.HasSameFiles(Plan(("a/x.cs", 1), ("a/z.cs", 2))).Should().BeFalse("another file");

        var next = FileSearchIndex.Create(Plan(("a/x.cs", 1), ("a/y.cs", 5), ("b/z.cs", 1)), Root, context, index);

        next.Items.Single(item => item.RelativePath == "a/x.cs").Should().BeSameAs(index.Items.Single(item => item.RelativePath == "a/x.cs"));
        next.Items.Single(item => item.RelativePath == "a").Should().BeSameAs(index.Items.Single(item => item.RelativePath == "a"));
        next.Items.Single(item => item.RelativePath == "a/y.cs").SizeBytes.Should().Be(5, "a reused row takes the new size");
        next.Items.Single(item => item.RelativePath == "a").SizeBytes.Should().Be(6);
    }

    [Fact]
    public void Paths_that_differ_only_in_case_are_two_rows()
    {
        var index = Create("docs/Readme.txt", "docs/README.txt");

        var again = FileSearchIndex.Create(Plan(("docs/Readme.txt", 1), ("docs/README.txt", 1)), Root, new Context(), index);

        again.Find("readme", matchCase: false, includeFolders: false).Should().HaveCount(2).And.OnlyHaveUniqueItems();
    }

    [Fact]
    public void Rows_ask_for_their_mode_only_when_it_is_read_and_again_after_a_change()
    {
        var context = new Context();
        var index = FileSearchIndex.Create(Plan(("a.cs", 1), ("b.cs", 1)), Root, context);

        context.Described.Should().Be(0, "building the index works out no mode");
        index.Items[0].EffectiveMode.Should().Be(CollectionMode.Listed);
        index.Items[0].SourceText.Should().Be("Local");
        context.Described.Should().Be(1);

        context.Version++;
        index.Items[0].ModeText.Should().Be("Listed");
        context.Described.Should().Be(2);
    }

    [Fact]
    public void A_search_over_100_000_files_takes_less_than_100_ms()
    {
        var files = Enumerable.Range(0, 100_000)
            .Select(index => ($"src/Module{index / 1000:D3}/Area{index / 100 % 10}/File{index:D6}{(index % 7 == 0 ? "Service" : "View")}.cs", (long?)index))
            .ToArray();
        var plan = Plan(files);

        var build = Stopwatch.StartNew();
        var index = FileSearchIndex.Create(plan, Root, new Context());
        build.Stop();
        index.FileCount.Should().Be(100_000);

        var timings = new Dictionary<string, double>();
        foreach (var (query, matchCase, includeFolders, expected) in new[]
        {
            ("service", false, false, 14_286),
            ("Area3/File", true, false, 10_000),
            ("module0", false, true, 100_000 + 1000 + 100),
            ("nothing-matches-this", false, false, 0),
            ("e", false, true, 100_000 + 1000 + 100)
        })
        {
            index.Find(query, matchCase, includeFolders).Should().HaveCount(expected, query);
            // The best of several runs: the machine may be busy with other tests.
            var best = Enumerable.Range(0, 5).Min(_ =>
            {
                var watch = Stopwatch.StartNew();
                index.Find(query, matchCase, includeFolders);
                return watch.Elapsed.TotalMilliseconds;
            });
            timings[query] = best;
        }

        output.WriteLine($"Index of 100 000 files: {build.ElapsedMilliseconds} ms; searches: {string.Join(", ", timings.Select(pair => $"'{pair.Key}' {pair.Value:F1} ms"))}");
        timings.Values.Should().OnlyContain(milliseconds => milliseconds < TimeBudget.Milliseconds(100));
        build.Elapsed.Should().BeLessThan(TimeBudget.Of(TimeSpan.FromSeconds(2)), "the index is built once per set of files");
    }

    private static long? Size(FileSearchIndex index, string relativePath)
    {
        return index.Items.Single(item => item.RelativePath == relativePath).SizeBytes;
    }

    private static FileSearchIndex Create(params string[] paths)
    {
        return FileSearchIndex.Create(Plan(paths.Select(path => (path, (long?)1)).ToArray()), Root, new Context());
    }

    private static FileSearchIndex Create(params (string Path, long? Size)[] files)
    {
        return FileSearchIndex.Create(Plan(files), Root, new Context());
    }

    private static CollectionPlan Plan(params (string Path, long? Size)[] files)
    {
        var items = files
            .Select(file => new CollectionPlanItem(Path.Combine(Root, file.Path), file.Path, CollectionMode.Full, file.Size, null))
            .OrderBy(item => item.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new CollectionPlan(items, new Dictionary<string, int>());
    }

    /// <summary>Gives every row the mode Listed from a local rule and counts the calls.</summary>
    private sealed class Context : ISearchResultContext
    {
        public int Version { get; set; }

        public int Described { get; private set; }

        public bool ShowAbsolutePaths => false;

        public void Describe(SearchResultItem item)
        {
            Described++;
            item.SetState(Version, new RuleResolution(CollectionMode.Listed, RuleSource.Local, null), null, null);
        }
    }
}
