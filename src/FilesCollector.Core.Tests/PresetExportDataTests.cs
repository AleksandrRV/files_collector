using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

public sealed class PresetExportDataTests
{
    [Fact]
    public void Round_trip_preserves_every_editable_field()
    {
        var preset = new Preset
        {
            Id = Guid.NewGuid(),
            Name = "Backend review",
            GlobalMode = CollectionMode.Signatures,
            ExtensionRules = [new ExtensionRule(".png", true, CollectionMode.Listed)],
            PathRules =
            [
                new PathRule("app/node_modules", PathRuleKind.Directory, CollectionMode.Excluded),
                new PathRule("src/App.cs", PathRuleKind.File, CollectionMode.Full)
            ],
            ScanOptions = new ScanOptions
            {
                IncludeAllExtensions = false,
                IncludeHidden = true,
                IncludeSystem = true,
                FollowReparsePoints = true,
                MaxFileSizeBytes = 5 * 1024 * 1024,
                BinaryFileMode = CollectionMode.Excluded,
                IncludePatterns = ["src/**"],
                ExcludePatterns = ["**/node_modules/**"],
                RedactRootPath = true,
                IncludeFileMetadataBlocks = false,
                SignaturesIncludePrivateMembers = true,
                InventoryRefreshMinutes = 7,
                GitIgnoreMode = GitIgnoreMode.Custom,
                GitIgnorePath = "tools/review.gitignore"
            }
        };

        var json = PresetExportData.FromPreset(preset).Serialize();
        var restored = PresetExportData.Deserialize(json).ToPreset("Restored", @"C:\roots\demo");

        restored.Name.Should().Be("Restored");
        restored.GlobalMode.Should().Be(CollectionMode.Signatures);
        restored.Id.Should().NotBe(preset.Id);
        restored.ScanRootPath.Should().Be(@"C:\roots\demo");
        restored.ExtensionRules.Should().BeEquivalentTo(preset.ExtensionRules);
        restored.PathRules.Should().BeEquivalentTo(preset.PathRules);
        restored.ScanOptions.Should().BeEquivalentTo(preset.ScanOptions);
    }

    [Fact]
    public void A_preset_that_does_not_remember_its_folder_imports_without_one()
    {
        var preset = new Preset { Id = Guid.NewGuid(), Name = "Any folder", ScanRootPath = @"C:\secret\place", RememberScanRoot = false };

        var json = PresetExportData.FromPreset(preset).Serialize();
        var restored = PresetExportData.Deserialize(json).ToPreset("Restored", @"C:\roots\demo");

        json.Should().Contain("\"rememberScanRoot\": false").And.NotContain("secret", "the folder itself is never exported");
        restored.RememberScanRoot.Should().BeFalse();
        restored.ScanRootPath.Should().BeEmpty("the preset keeps whatever folder is open");
    }

    [Fact]
    public void A_file_without_the_remember_option_remembers_the_folder()
    {
        // Files exported before step 22, and presets saved before it (decision 8: on by default).
        const string json = """{ "$schema": "files-collector-preset-v2", "name": "Old" }""";

        var restored = PresetExportData.Deserialize(json).ToPreset("Old", @"C:\roots\demo");

        restored.RememberScanRoot.Should().BeTrue();
        restored.ScanRootPath.Should().Be(@"C:\roots\demo");
        new Preset().RememberScanRoot.Should().BeTrue();
    }

    [Fact]
    public void A_file_without_the_private_members_option_imports_with_it_off()
    {
        // Files exported before the option existed.
        const string json = """{ "$schema": "files-collector-preset-v2", "name": "Old", "scan": { "includeHidden": true } }""";

        PresetExportData.Deserialize(json).ToPreset("Old", @"C:\roots\demo").ScanOptions.SignaturesIncludePrivateMembers.Should().BeFalse();
        PresetExportData.FromPreset(new Preset { Name = "Demo", ScanOptions = new ScanOptions { SignaturesIncludePrivateMembers = true } }).Serialize()
            .Should().Contain("\"signaturesIncludePrivateMembers\": true");
    }

    [Fact]
    public void Gitignore_path_is_omitted_when_the_option_is_not_used()
    {
        var json = PresetExportData.FromPreset(new Preset { Name = "Demo" }).Serialize();

        json.Should().NotContain("gitIgnorePath");
        PresetExportData.Deserialize(json).ToPreset("Demo", @"C:\roots\demo").ScanOptions.GitIgnorePath.Should().BeEmpty();
    }

    [Theory]
    [InlineData("\"gitIgnorePath\": \"tools/.gitignore\"", GitIgnoreMode.Custom, "tools/.gitignore")]
    [InlineData("\"gitIgnorePath\": null", GitIgnoreMode.Auto, "")]
    [InlineData("\"includeHidden\": false", GitIgnoreMode.Auto, "")]
    public void A_version_1_file_imports_with_the_matching_mode(string scanProperty, GitIgnoreMode mode, string path)
    {
        var json = $$"""{ "$schema": "files-collector-preset-v1", "name": "Old", "scan": { {{scanProperty}} } }""";

        var options = PresetExportData.Deserialize(json).ToPreset("Old", @"C:\roots\demo").ScanOptions;

        options.GitIgnoreMode.Should().Be(mode);
        options.GitIgnorePath.Should().Be(path);
    }

    [Theory]
    [InlineData(GitIgnoreMode.Auto)]
    [InlineData(GitIgnoreMode.Off)]
    public void Modes_without_a_file_round_trip_and_omit_the_path(GitIgnoreMode mode)
    {
        var json = PresetExportData.FromPreset(new Preset { Name = "Demo", ScanOptions = new ScanOptions { GitIgnoreMode = mode, GitIgnorePath = "left/over" } }).Serialize();

        json.Should().Contain($"\"gitIgnoreMode\": \"{mode}\"").And.NotContain("gitIgnorePath");
        PresetExportData.Deserialize(json).ToPreset("Demo", @"C:\roots\demo").ScanOptions.GitIgnoreMode.Should().Be(mode);
    }

    [Fact]
    public void A_chosen_mode_needs_a_file()
    {
        var import = () => PresetExportData.Deserialize("""{ "$schema": "files-collector-preset-v2", "scan": { "gitIgnoreMode": "Custom" } }""");

        import.Should().Throw<InvalidDataException>()
            .Which.Message.Should().Contain("$.scan.gitIgnorePath").And.Contain("required when gitIgnoreMode is \"Custom\"");
    }

    [Fact]
    public void An_unknown_mode_is_rejected()
    {
        var import = () => PresetExportData.Deserialize("""{ "$schema": "files-collector-preset-v2", "scan": { "gitIgnoreMode": "Sometimes" } }""");

        import.Should().Throw<InvalidDataException>().Which.Message.Should().Contain("$.scan.gitIgnoreMode").And.Contain("\"Auto\", \"Custom\", \"Off\"");
    }

    [Fact]
    public void Serialized_file_is_human_readable()
    {
        var preset = new Preset
        {
            Name = "Demo",
            PathRules = [new PathRule("build", PathRuleKind.Directory, CollectionMode.Excluded)]
        };

        var json = PresetExportData.FromPreset(preset).Serialize();

        json.Should().Contain("\"$schema\": \"files-collector-preset-v2\"");
        json.Should().Contain("\"gitIgnoreMode\": \"Auto\"");
        json.Should().Contain("\"defaultMode\": \"Full\"");
        json.Should().Contain("\"type\": \"Directory\"");
        json.Should().Contain("\"mode\": \"Excluded\"");
        json.Should().NotContain(Convert.ToChar((byte)0).ToString());
        json.Split('\n').Should().HaveCountGreaterThan(10);
    }

    [Fact]
    public void Deserialize_rejects_unknown_schema()
    {
        var act = () => PresetExportData.Deserialize("""{ "name": "x" }""");

        act.Should().Throw<InvalidDataException>().WithMessage("*$schema*");
    }

    [Fact]
    public void Deserialize_reports_broken_json_clearly()
    {
        var act = () => PresetExportData.Deserialize("{ not valid json ");

        act.Should().Throw<InvalidDataException>().WithMessage("*not valid JSON*");
    }
}
