using System.Text;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>
/// The shortcuts added for speed (literal suffix of .gitignore patterns, folder-by-folder
/// .gitignore decisions, extension rules by extension) must not change any decision.
/// </summary>
public sealed class PlannerShortcutEquivalenceTests
{
    private static readonly string[] PatternPieces = ["*", "**", "?", "a", "b", "B", ".", "log", "/", "\\", "[ab]", "x", "ж", " ", "#"];
    private static readonly string[] PathPieces = ["a", "b", "A", "/", ".", "log", "LOG", "x", "ж", " ", "ab", "\u212A", "ı"];
    private static readonly string[] GitIgnorePieces = ["*", "a", "b", "/", "x", "**", ".git", "sub"];
    private static readonly string[] FolderNames = ["a", "b", "x", "sub", ".git", "A"];

    [Fact]
    public void Gitignore_patterns_decide_as_their_regular_expressions()
    {
        var random = new Random(3);
        var mismatches = new List<string>();
        for (var round = 0; round < 2_000; round++)
        {
            var line = (random.Next(4) == 0 ? "!" : string.Empty) + Build(random, PatternPieces, 1, 6);
            if (GitIgnorePattern.TryParse(line) is not { } pattern)
            {
                continue;
            }

            var path = RuleSet.NormalizeRelativePath(Build(random, PathPieces, 1, 8));
            if (pattern.IsMatch(path, isDirectory: false) != pattern.IsMatchByRegex(path, isDirectory: false) ||
                pattern.IsMatch(path, isDirectory: true) != pattern.IsMatchByRegex(path, isDirectory: true))
            {
                mismatches.Add($"'{line}' vs '{path}'");
            }
        }

        mismatches.Should().BeEmpty();
    }

    [Fact]
    public void The_plan_drops_exactly_the_files_the_gitignore_filter_ignores()
    {
        var random = new Random(5);
        for (var round = 0; round < 40; round++)
        {
            var root = Path.Combine(Path.GetTempPath(), "FilesCollectorEquivalence");
            var lines = Enumerable.Range(0, random.Next(1, 6)).Select(_ => (random.Next(4) == 0 ? "!" : string.Empty) + Build(random, GitIgnorePieces, 1, 4)).ToArray();
            var baseFolder = random.Next(3) == 0 ? "sub" : string.Empty;
            var filter = GitIgnoreFilter.Create(Path.Combine(root, baseFolder, ".gitignore"), root, lines);
            var files = Enumerable.Range(0, 200)
                .Select(index => string.Join('/', Enumerable.Range(0, random.Next(1, 5)).Select(_ => FolderNames[random.Next(FolderNames.Length)])) + $"/f{index}.txt")
                .Select(path => new FileInventoryEntry(Path.Combine(root, path), path, ".txt", 10, false, false, true, null))
                .ToList();
            var inventory = new FileInventorySnapshot { RootPath = root, Files = files };
            inventory.SortFilesByPath();

            var plan = new CollectionPlanner(null!).CreatePlan(inventory, new RuleSet(), [], new ScanOptions(), filter);

            plan.Items.Select(item => item.RelativePath).Should().Equal(
                inventory.Files.Where(file => !filter.IsIgnored(file.RelativePath, isDirectory: false)).Select(file => file.RelativePath),
                $"lines: {string.Join(" | ", lines)}; base: '{baseFolder}'");
        }
    }

    [Fact]
    public void The_last_extension_rule_wins_whatever_its_spelling()
    {
        var root = Path.Combine(Path.GetTempPath(), "FilesCollectorEquivalence");
        var inventory = new FileInventorySnapshot
        {
            RootPath = root,
            Files = [new FileInventoryEntry(Path.Combine(root, "a.ts"), "a.ts", ".ts", 10, false, false, true, null)]
        };
        List<ExtensionRule> rules = [new("ts", true, CollectionMode.Listed), new(" .TS ", true, CollectionMode.Signatures)];

        var plan = new CollectionPlanner(null!).CreatePlan(inventory, new RuleSet(), rules, new ScanOptions());

        plan.Items.Single().Mode.Should().Be(CollectionMode.Signatures);
    }

    [Fact]
    public void An_unsorted_inventory_gives_the_same_plan_in_path_order()
    {
        var root = Path.Combine(Path.GetTempPath(), "FilesCollectorEquivalence");
        string[] paths = ["b/x.txt", "a-c/y.txt", "a/b.txt", "README.txt", "Readme.txt", "a/B.txt"];
        var inventory = new FileInventorySnapshot
        {
            RootPath = root,
            Files = paths.Select(path => new FileInventoryEntry(Path.Combine(root, path), path, ".txt", 10, false, false, true, null)).ToList()
        };

        var plan = new CollectionPlanner(null!).CreatePlan(inventory, new RuleSet(), [], new ScanOptions());
        inventory.SortFilesByPath();

        // A stable sort: paths that differ only in case keep the order of the inventory.
        var expected = paths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
        plan.Items.Select(item => item.RelativePath).Should().Equal(expected);
        inventory.Files.Select(file => file.RelativePath).Should().Equal(expected);
    }

    private static string Build(Random random, string[] pieces, int minimum, int maximum)
    {
        var builder = new StringBuilder();
        for (var count = random.Next(minimum, maximum + 1); count > 0; count--)
        {
            builder.Append(pieces[random.Next(pieces.Length)]);
        }

        return builder.ToString();
    }
}
