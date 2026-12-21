using System.Diagnostics;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace FilesCollector.Core.Tests;

/// <summary>
/// The plan of a large project is recalculated after every change in the window, so it must
/// stay fast: 100,000 files, 20 patterns and 200 path rules in under 200 ms (it took about
/// 3 s before step 8). The time is the best of several runs, which filters out a busy
/// machine; the limit holds for the Debug build that <c>run-tests.bat</c> uses.
/// </summary>
[Collection(PerformanceTestGroup.Name)]
public sealed class PlannerPerformanceTests
{
    private const int FileCount = 100_000;
    private static readonly TimeSpan Limit = TimeBudget.Of(TimeSpan.FromMilliseconds(200));

    private readonly ITestOutputHelper _output;

    public PlannerPerformanceTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void A_large_project_is_planned_in_under_200_ms()
    {
        var project = LargeProject.Create();

        var (elapsed, plan) = MeasureBest(() => Plan(project, gitIgnore: null));

        _output.WriteLine($"Best of 5: {elapsed.TotalMilliseconds:F0} ms for {plan.Items.Count} files.");
        plan.Items.Should().HaveCount(FileCount);
        plan.FullCount.Should().BePositive();
        plan.ExcludedCount.Should().BePositive();
        elapsed.Should().BeLessThan(Limit);
    }

    [Fact]
    public void A_large_project_with_a_gitignore_file_is_planned_in_under_200_ms()
    {
        var project = LargeProject.Create();
        var gitIgnore = GitIgnoreFilter.Create(
            Path.Combine(project.Inventory.RootPath, ".gitignore"),
            project.Inventory.RootPath,
            ["node_modules/", "build/", "*.log", "!build/keep.xml", "**/d5/", "*.tmp", "/docs/d1*/", "*.cache", "out/", "# comment"]);

        var (elapsed, plan) = MeasureBest(() => Plan(project, gitIgnore));

        _output.WriteLine($"Best of 5: {elapsed.TotalMilliseconds:F0} ms for {plan.Items.Count} of {FileCount} files.");
        plan.Items.Should().HaveCountLessThan(FileCount).And.HaveCountGreaterThan(FileCount / 3);
        elapsed.Should().BeLessThan(Limit);
    }

    private static CollectionPlan Plan(LargeProject project, GitIgnoreFilter? gitIgnore)
    {
        return new CollectionPlanner(new NoFileSystem()).CreatePlan(
            project.Inventory,
            project.Rules,
            project.ExtensionRules,
            project.Options,
            gitIgnore,
            CollectionMode.Full,
            contentProbe: null);
    }

    private static (TimeSpan Elapsed, CollectionPlan Plan) MeasureBest(Func<CollectionPlan> createPlan)
    {
        var plan = createPlan();
        var best = TimeSpan.MaxValue;
        for (var run = 0; run < 5; run++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            var stopwatch = Stopwatch.StartNew();
            plan = createPlan();
            stopwatch.Stop();
            best = stopwatch.Elapsed < best ? stopwatch.Elapsed : best;
        }

        return (best, plan);
    }

    /// <summary>
    /// A generated project: 2,000 folders up to six levels deep, every tenth file name in
    /// Cyrillic, files in path order as the inventory store keeps them.
    /// </summary>
    private sealed record LargeProject(FileInventorySnapshot Inventory, RuleSet Rules, List<ExtensionRule> ExtensionRules, ScanOptions Options)
    {
        public static LargeProject Create()
        {
            var random = new Random(42);
            string[] topLevel = ["src", "tests", "docs", "node_modules", "build", "lib", "Документы"];
            string[] extensions = [".cs", ".ts", ".js", ".json", ".md", ".txt", ".py", ".xml", ".yml", ".css", ".png", ".dll", ".log", string.Empty];
            var folders = Enumerable.Range(0, 2000)
                .Select(_ => string.Join('/', Enumerable.Range(0, random.Next(1, 7)).Select(level => level == 0 ? topLevel[random.Next(topLevel.Length)] : $"d{random.Next(40)}")))
                .ToArray();
            var root = Path.Combine(Path.GetTempPath(), "FilesCollectorPerformance");
            var files = new List<FileInventoryEntry>(FileCount);
            var extensionCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < FileCount; index++)
            {
                var extension = extensions[random.Next(extensions.Length)];
                var name = index % 10 == 0 ? $"файл{index}{extension}" : $"file{index}{extension}";
                var relativePath = $"{folders[random.Next(folders.Length)]}/{name}";
                var key = FileExtensions.FromFileName(name);
                extensionCounts[key] = extensionCounts.GetValueOrDefault(key) + 1;
                files.Add(new FileInventoryEntry(Path.Combine(root, relativePath), relativePath, key, random.Next(100, 200_000), random.Next(50) == 0, false, true, null));
            }

            var inventory = new FileInventorySnapshot { RootPath = root, Files = files, ExtensionCounts = extensionCounts };
            inventory.SortFilesByPath();

            var rules = new RuleSet();
            for (var index = 0; index < 200; index++)
            {
                var mode = (CollectionMode)random.Next(4);
                if (index % 2 == 0)
                {
                    rules.SetRule(folders[random.Next(folders.Length)], PathRuleKind.Directory, mode);
                }
                else
                {
                    rules.SetRule(files[random.Next(files.Count)].RelativePath, PathRuleKind.File, mode);
                }
            }

            var options = new ScanOptions
            {
                IncludePatterns = ["src/**", "tests/**", "docs/**", "lib/**", "Документы/**", "*.md", "**/*.json", "build/**/*.xml", "*.yml", "**/d1?/**"],
                ExcludePatterns = ["**/bin/**", "**/obj/**", "*.min.js", "**/d7/*", "*.log", "docs/d2?/**", "**/*.Designer.cs", "tests/**/fixtures/**", "*.tmp", "lib/d9/**"]
            };
            List<ExtensionRule> extensionRules = [new(".txt", false, CollectionMode.Full), new("TS", true, CollectionMode.Signatures), new(".css", true, CollectionMode.Listed)];
            return new LargeProject(inventory, rules, extensionRules, options);
        }
    }

    /// <summary>The planner reads the inventory only; the file system is never touched.</summary>
    private sealed class NoFileSystem : IFileSystem
    {
        public DirectoryReadResult GetChildren(string directoryPath, IReadOnlyCollection<string>? excludedDirectories)
        {
            throw new InvalidOperationException("The inventory overload must not read the file system.");
        }
    }
}
