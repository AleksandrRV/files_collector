using System.Text.Json;
using FilesCollector.Core.Presets;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.Presets;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>Presets of schema version 1 are migrated to version 2, with a backup of the folder.</summary>
public sealed class PresetMigrationTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "migration-" + Guid.NewGuid().ToString("N"));
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };
    private readonly AppPaths _appPaths;

    public PresetMigrationTests()
    {
        _appPaths = new AppPaths(Path.Combine(_testDirectory, "app", "FilesCollector.exe"), Path.Combine(_testDirectory, "local"));
    }

    [Fact]
    public void Version_1_presets_are_migrated_and_the_old_files_are_kept_in_a_backup()
    {
        var root = Path.Combine(_testDirectory, "project");
        var withFile = WriteVersion1("With file", root, Path.Combine(root, "config", ".gitignore"));
        var outside = WriteVersion1("Outside", root, Path.Combine(_testDirectory, "shared", ".gitignore"));
        var without = WriteVersion1("Without", root, string.Empty);
        var originals = ReadFolder(_appPaths.PresetsDirectory);

        var repository = new JsonPresetRepository(_appPaths, NullLogger<JsonPresetRepository>.Instance);
        var presets = repository.GetAll().ToDictionary(preset => preset.Id);

        presets[withFile].ScanOptions.GitIgnoreMode.Should().Be(GitIgnoreMode.Custom);
        presets[withFile].ScanOptions.GitIgnorePath.Should().Be("config/.gitignore", "a file inside the root is stored relative to it");
        presets[outside].ScanOptions.GitIgnoreMode.Should().Be(GitIgnoreMode.Custom);
        presets[outside].ScanOptions.GitIgnorePath.Should().Be(Path.Combine(_testDirectory, "shared", ".gitignore"), "a file outside the root keeps its absolute path");
        presets[without].ScanOptions.GitIgnoreMode.Should().Be(GitIgnoreMode.Auto, "a preset without a file gets the new default");
        presets.Values.Should().OnlyContain(preset => preset.SchemaVersion == Preset.CurrentSchemaVersion);

        foreach (var id in new[] { withFile, outside, without })
        {
            using var stored = JsonDocument.Parse(File.ReadAllText(Path.Combine(_appPaths.PresetsDirectory, $"{id:N}.json")));
            stored.RootElement.GetProperty("SchemaVersion").GetInt32().Should().Be(2, "the file itself is migrated");
        }

        var backup = Directory.GetDirectories(_appPaths.PresetsDirectory).Should().ContainSingle().Which;
        Path.GetFileName(backup).Should().StartWith("backup-v1-");
        ReadFolder(backup).Should().BeEquivalentTo(originals, "the backup is the folder as it was");
    }

    [Fact]
    public void The_migration_runs_once()
    {
        WriteVersion1("Old", Path.Combine(_testDirectory, "project"), string.Empty);

        new JsonPresetRepository(_appPaths, NullLogger<JsonPresetRepository>.Instance).GetAll();
        new JsonPresetRepository(_appPaths, NullLogger<JsonPresetRepository>.Instance).GetAll();

        Directory.GetDirectories(_appPaths.PresetsDirectory).Should().ContainSingle("current files need no new backup");
    }

    [Fact]
    public void Presets_of_the_current_version_need_no_backup()
    {
        var repository = new JsonPresetRepository(_appPaths, NullLogger<JsonPresetRepository>.Instance);
        repository.Save(new Preset { Name = "New", ScanOptions = new ScanOptions { GitIgnoreMode = GitIgnoreMode.Off } });

        new JsonPresetRepository(_appPaths, NullLogger<JsonPresetRepository>.Instance).GetAll()
            .Should().Contain(preset => preset.Name == "New" && preset.ScanOptions.GitIgnoreMode == GitIgnoreMode.Off);
        Directory.GetDirectories(_appPaths.PresetsDirectory).Should().BeEmpty();
    }

    [Fact]
    public void A_preset_of_a_newer_version_is_not_read()
    {
        Directory.CreateDirectory(_appPaths.PresetsDirectory);
        var id = Guid.NewGuid();
        File.WriteAllText(Path.Combine(_appPaths.PresetsDirectory, $"{id:N}.json"), $$"""{ "SchemaVersion": 3, "Id": "{{id}}", "Name": "Future" }""");

        new JsonPresetRepository(_appPaths, NullLogger<JsonPresetRepository>.Instance).Get(id).Should().BeNull();
    }

    [Fact]
    public void The_migration_in_memory_does_not_need_the_repository()
    {
        var preset = new Preset { SchemaVersion = 1, ScanRootPath = Path.Combine(_testDirectory, "p"), ScanOptions = new ScanOptions { GitIgnorePath = Path.Combine(_testDirectory, "p", ".gitignore") } };

        PresetMigration.MigrateToCurrent(preset).Should().BeTrue();
        PresetMigration.MigrateToCurrent(preset).Should().BeFalse("it is current now");

        preset.ScanOptions.GitIgnoreMode.Should().Be(GitIgnoreMode.Custom);
        preset.ScanOptions.GitIgnorePath.Should().Be(".gitignore");
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private static Dictionary<string, string> ReadFolder(string directory)
    {
        return Directory.GetFiles(directory).ToDictionary(path => Path.GetFileName(path), File.ReadAllText);
    }

    /// <summary>A preset file as version 1 wrote it (no GitIgnoreMode, absolute path).</summary>
    private Guid WriteVersion1(string name, string root, string gitIgnorePath)
    {
        Directory.CreateDirectory(_appPaths.PresetsDirectory);
        var id = Guid.NewGuid();
        var json = JsonSerializer.Serialize(new
        {
            SchemaVersion = 1,
            Id = id,
            Name = name,
            CreatedAt = DateTimeOffset.Now,
            UpdatedAt = DateTimeOffset.Now,
            GlobalMode = "Full",
            ExtensionRules = Array.Empty<object>(),
            PathRules = Array.Empty<object>(),
            ScanOptions = new { IncludeAllExtensions = true, MaxFileSizeBytes = 5242880, GitIgnorePath = gitIgnorePath },
            ScanRootPath = root
        }, IndentedJson);
        File.WriteAllText(Path.Combine(_appPaths.PresetsDirectory, $"{id:N}.json"), json);
        return id;
    }
}
