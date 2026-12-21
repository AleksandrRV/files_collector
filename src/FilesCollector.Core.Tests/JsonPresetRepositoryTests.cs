using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.Presets;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FilesCollector.Core.Tests;

public sealed class JsonPresetRepositoryTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void First_read_creates_the_default_preset()
    {
        var repository = CreateRepository();

        var presets = repository.GetAll();

        presets.Should().ContainSingle();
        presets[0].Id.Should().Be(PresetDefaults.DefaultPresetId);
        presets[0].Name.Should().Be("Default");
        presets[0].GlobalMode.Should().Be(CollectionMode.Full);
    }

    [Fact]
    public void Saved_preset_is_available_after_repository_is_recreated()
    {
        var repository = CreateRepository();
        var now = DateTimeOffset.Now;
        var preset = new Preset
        {
            Id = Guid.NewGuid(),
            Name = "Backend review",
            CreatedAt = now,
            UpdatedAt = now,
            PathRules = [new PathRule("app/node_modules", PathRuleKind.Directory, CollectionMode.Excluded)]
        };

        repository.Save(preset);
        var recreatedRepository = CreateRepository();
        var restored = recreatedRepository.Get(preset.Id);

        restored.Should().NotBeNull();
        restored!.Name.Should().Be("Backend review");
        restored.PathRules.Should().ContainSingle();
        restored.PathRules[0].RelativePath.Should().Be("app/node_modules");
        restored.PathRules[0].Mode.Should().Be(CollectionMode.Excluded);
    }

    [Fact]
    public void The_remember_scan_root_option_is_stored_and_on_for_older_files()
    {
        var repository = CreateRepository();
        var now = DateTimeOffset.Now;
        var anyFolder = new Preset { Id = Guid.NewGuid(), Name = "Any folder", CreatedAt = now, UpdatedAt = now, RememberScanRoot = false };
        var older = new Preset { Id = Guid.NewGuid(), Name = "Older", CreatedAt = now, UpdatedAt = now, ScanRootPath = _testDirectory };
        repository.Save(anyFolder);
        repository.Save(older);
        // A preset saved before step 22 has no such property.
        var executablePath = Path.Combine(_testDirectory, "files-collector", "FilesCollector.exe");
        var olderPath = Path.Combine(new AppPaths(executablePath, _testDirectory).LocalDataDirectory, "presets", $"{older.Id:N}.json");
        var text = File.ReadAllText(olderPath);
        text.Should().ContainEquivalentOf("\"rememberScanRoot\"");
        File.WriteAllText(olderPath, System.Text.RegularExpressions.Regex.Replace(text, @"\s*""rememberScanRoot""\s*:\s*true\s*,?", string.Empty, System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        File.ReadAllText(olderPath).Should().NotContainEquivalentOf("rememberScanRoot");

        var recreated = CreateRepository();

        recreated.Get(anyFolder.Id)!.RememberScanRoot.Should().BeFalse();
        var restoredOlder = recreated.Get(older.Id)!;
        restoredOlder.RememberScanRoot.Should().BeTrue("decision 8: presets saved before the option open their folder as before");
        restoredOlder.ScanRootPath.Should().Be(_testDirectory);
    }

    [Fact]
    public void Save_with_a_locked_index_keeps_the_preset_file_and_recovers_on_retry()
    {
        var repository = CreateRepository();
        var now = DateTimeOffset.Now;
        var alphaId = Guid.NewGuid();
        repository.Save(new Preset { Id = alphaId, Name = "Alpha", CreatedAt = now, UpdatedAt = now });

        var executablePath = Path.Combine(_testDirectory, "files-collector", "FilesCollector.exe");
        var presetsDirectory = Path.Combine(new AppPaths(executablePath, _testDirectory).LocalDataDirectory, "presets");
        var indexPath = Path.Combine(presetsDirectory, "index.json");
        var betaId = Guid.NewGuid();
        var beta = new Preset { Id = betaId, Name = "Beta", CreatedAt = now, UpdatedAt = now };

        try
        {
            using (File.Open(indexPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                repository.Save(beta);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Expected when the active lock prevents replacing index.json
            // (on Windows File.Move over a locked target reports access denied).
        }

        // The preset file survives even though its index entry could not be written...
        File.Exists(Path.Combine(presetsDirectory, $"{betaId:N}.json")).Should().BeTrue();

        // ...and saving again once the lock is released restores full consistency:
        // neither Alpha nor Beta disappears from the repository.
        repository.Save(beta);
        CreateRepository().GetAll().Select(preset => preset.Name)
            .Should().Contain("Alpha").And.Contain("Beta");
    }

    [Fact]
    public void Default_preset_cannot_be_deleted()
    {
        var repository = CreateRepository();

        var deleted = repository.Delete(PresetDefaults.DefaultPresetId);

        deleted.Should().BeFalse();
        repository.Get(PresetDefaults.DefaultPresetId).Should().NotBeNull();
    }

    [Fact]
    public void A_deleted_preset_leaves_the_list_and_a_second_delete_reports_nothing_to_delete()
    {
        var repository = CreateRepository();
        var preset = PresetDefaults.CreateDefault(DateTimeOffset.Now);
        preset.Id = Guid.NewGuid();
        preset.Name = "Temporary";
        repository.Save(preset);

        repository.Delete(preset.Id).Should().BeTrue();

        repository.Get(preset.Id).Should().BeNull();
        CreateRepository().GetAll().Select(item => item.Name).Should().Equal("Default");
        repository.Delete(preset.Id).Should().BeFalse("the file is gone");
    }

    [Fact]
    public void A_damaged_preset_file_is_skipped_and_the_others_stay_usable()
    {
        var repository = CreateRepository();
        var preset = PresetDefaults.CreateDefault(DateTimeOffset.Now);
        preset.Id = Guid.NewGuid();
        preset.Name = "Damaged";
        repository.Save(preset);
        File.WriteAllText(Path.Combine(PresetsDirectory, $"{preset.Id:N}.json"), "{ not json");

        var reopened = CreateRepository();

        reopened.Get(preset.Id).Should().BeNull();
        reopened.GetAll().Select(item => item.Name).Should().Equal("Default");
    }

    [Fact]
    public void A_name_that_is_taken_is_refused_when_saving()
    {
        var repository = CreateRepository();
        var preset = PresetDefaults.CreateDefault(DateTimeOffset.Now);
        preset.Id = Guid.NewGuid();
        preset.Name = " default ";

        var save = () => repository.Save(preset);

        save.Should().Throw<ArgumentException>();
        repository.GetAll().Should().ContainSingle();
    }

    private string PresetsDirectory => new AppPaths(Path.Combine(_testDirectory, "files-collector", "FilesCollector.exe"), _testDirectory).PresetsDirectory;

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    [Fact]
    public void Selected_gitignore_file_is_stored_in_the_preset()
    {
        var repository = CreateRepository();
        var now = DateTimeOffset.Now;
        var preset = new Preset
        {
            Id = Guid.NewGuid(),
            Name = "With gitignore",
            CreatedAt = now,
            UpdatedAt = now,
            ScanOptions = new ScanOptions { GitIgnoreMode = GitIgnoreMode.Custom, GitIgnorePath = "  tools/.gitignore  " }
        };

        repository.Save(preset);
        var restored = CreateRepository().Get(preset.Id);

        restored.Should().NotBeNull();
        restored!.ScanOptions.GitIgnoreMode.Should().Be(GitIgnoreMode.Custom);
        restored.ScanOptions.GitIgnorePath.Should().Be("tools/.gitignore");
    }

    [Theory]
    [InlineData(GitIgnoreMode.Auto)]
    [InlineData(GitIgnoreMode.Off)]
    public void Only_a_chosen_file_keeps_its_path(GitIgnoreMode mode)
    {
        var repository = CreateRepository();
        var preset = new Preset { Id = Guid.NewGuid(), Name = "Mode " + mode, ScanOptions = new ScanOptions { GitIgnoreMode = mode, GitIgnorePath = "left/over" } };

        repository.Save(preset);
        var restored = CreateRepository().Get(preset.Id)!;

        restored.ScanOptions.GitIgnoreMode.Should().Be(mode);
        restored.ScanOptions.GitIgnorePath.Should().BeEmpty();
    }

    [Fact]
    public void A_chosen_mode_without_a_file_falls_back_to_auto()
    {
        var repository = CreateRepository();
        var preset = new Preset { Id = Guid.NewGuid(), Name = "No file", ScanOptions = new ScanOptions { GitIgnoreMode = GitIgnoreMode.Custom } };

        repository.Save(preset);

        CreateRepository().Get(preset.Id)!.ScanOptions.GitIgnoreMode.Should().Be(GitIgnoreMode.Auto);
    }

    [Fact]
    public void A_preset_saved_without_a_gitignore_file_reports_an_empty_path()
    {
        var repository = CreateRepository();

        var restored = repository.Get(PresetDefaults.DefaultPresetId);

        restored.Should().NotBeNull();
        restored!.ScanOptions.GitIgnorePath.Should().BeEmpty();
        restored.ScanOptions.GitIgnoreMode.Should().Be(GitIgnoreMode.Auto, "new presets find the .gitignore files automatically");
    }

    private JsonPresetRepository CreateRepository()
    {
        var executablePath = Path.Combine(_testDirectory, "files-collector", "FilesCollector.exe");
        var paths = new AppPaths(executablePath, _testDirectory);
        return new JsonPresetRepository(paths, NullLogger<JsonPresetRepository>.Instance);
    }
}
