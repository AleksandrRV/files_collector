using FilesCollector.Core.Inventory;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FilesCollector.Infrastructure.FileSystem;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>The exclude patterns a new preset starts with.</summary>
public sealed class RecommendedExclusionsTests
{
    [Fact]
    public void A_new_default_preset_starts_with_the_recommended_exclusions()
    {
        var preset = PresetDefaults.CreateDefault(DateTimeOffset.Now);

        preset.ScanOptions.ExcludePatterns.Should().Equal(RecommendedExclusions.Patterns);
        preset.ScanOptions.ExcludePatterns.Should().NotBeSameAs(RecommendedExclusions.Patterns, "each preset gets its own list to edit");
        PresetDefaults.CreateScanOptions().ExcludePatterns.Should().Equal(RecommendedExclusions.Patterns);
        new ScanOptions().ExcludePatterns.Should().BeEmpty("presets saved before keep their own patterns: nothing is added behind the user's back");
    }

    [Theory]
    [InlineData("web/node_modules/react/index.js")]
    [InlineData("src/App/bin/Debug/App.dll.config")]
    [InlineData("src/App/obj/project.assets.json")]
    [InlineData("dist/bundle.js")]
    [InlineData("build/output.txt")]
    [InlineData(".venv/lib/site.py")]
    [InlineData("pkg/__pycache__/mod.cpython-312.pyc")]
    [InlineData(".idea/workspace.xml")]
    [InlineData(".vs/App/v17/.suo")]
    [InlineData("coverage/lcov.info")]
    [InlineData(".env")]
    [InlineData("config/.env.production")]
    [InlineData("certs/server.pem")]
    [InlineData("certs/SERVER.KEY")]
    [InlineData("signing/app.pfx")]
    [InlineData("keys/id_rsa")]
    [InlineData("keys/id_rsa.pub")]
    [InlineData("src/App/secrets.json")]
    public void Build_output_dependencies_caches_and_secret_files_are_excluded(string path)
    {
        Plan(path).Should().Match<CollectionPlanItem>(item => item.Mode == CollectionMode.Excluded && item.Reason == ReasonCodes.ExcludedPattern);
    }

    [Theory]
    [InlineData("src/Program.cs")]
    [InlineData("src/binary/Reader.cs")]
    [InlineData("docs/building.md")]
    [InlineData("src/distance.py")]
    [InlineData("README.md")]
    [InlineData("src/environment.ts")]
    [InlineData("src/keys.ts")]
    [InlineData("appsettings.json")]
    public void The_source_of_a_project_stays(string path)
    {
        Plan(path).Mode.Should().Be(CollectionMode.Full);
    }

    [Fact]
    public void A_reset_keeps_nothing_but_the_recommended_patterns_and_names_the_others()
    {
        RecommendedExclusions.AreRecommended(RecommendedExclusions.Patterns.Reverse().Select(pattern => " " + pattern.ToUpperInvariant() + " ").Append(string.Empty)).Should().BeTrue("order, case and blank lines do not matter");
        RecommendedExclusions.AreRecommended(RecommendedExclusions.Patterns.Skip(1)).Should().BeFalse();
        RecommendedExclusions.AreRecommended([.. RecommendedExclusions.Patterns, "*.log"]).Should().BeFalse();

        RecommendedExclusions.GetCustomPatterns([.. RecommendedExclusions.Patterns, "*.log", " *.LOG ", "", "tmp/**"]).Should().Equal("*.log", "tmp/**");
        RecommendedExclusions.GetCustomPatterns(RecommendedExclusions.Patterns).Should().BeEmpty();
        RecommendedExclusions.CreateList().Should().Equal(RecommendedExclusions.Patterns).And.NotBeSameAs(RecommendedExclusions.CreateList());
    }

    private static CollectionPlanItem Plan(string relativePath)
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "recommended"));
        var snapshot = new FileInventorySnapshot
        {
            RootPath = root,
            Files = [new FileInventoryEntry(Path.Combine(root, relativePath), relativePath, Path.GetExtension(relativePath), 10, false, false, true, null)]
        };
        var options = PresetDefaults.CreateScanOptions();
        options.IncludeHidden = true;
        return new CollectionPlanner(new WindowsFileSystem()).CreatePlan(snapshot, new RuleSet(), [], options).Items.Single();
    }
}
