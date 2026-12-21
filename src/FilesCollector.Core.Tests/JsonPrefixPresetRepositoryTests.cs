using FilesCollector.Core.Prefixes;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.Prefixes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FilesCollector.Core.Tests;

public sealed class JsonPrefixPresetRepositoryTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Saved_prefix_preset_is_restored_after_repository_is_recreated()
    {
        var repository = CreateRepository();
        var now = DateTimeOffset.Now;
        var preset = new PrefixPreset
        {
            Id = Guid.NewGuid(),
            Name = "Code review",
            Content = "Review public API changes.",
            CreatedAt = now,
            UpdatedAt = now
        };

        repository.Save(preset);
        var restored = CreateRepository().Get(preset.Id);

        restored.Should().NotBeNull();
        restored!.Name.Should().Be("Code review");
        restored.Content.Should().Be("Review public API changes.");
    }

    [Fact]
    public void A_prefix_preset_without_an_id_gets_one_and_a_deleted_one_is_gone()
    {
        var repository = CreateRepository();
        var preset = new PrefixPreset { Name = "  Review  ", Content = null! };

        repository.Save(preset);

        var stored = repository.GetAll().Should().ContainSingle().Subject;
        stored.Id.Should().NotBeEmpty();
        stored.Name.Should().Be("Review", "the name is trimmed");
        stored.Content.Should().BeEmpty();
        stored.CreatedAt.Should().NotBe(default);
        repository.Delete(stored.Id).Should().BeTrue();
        repository.Delete(stored.Id).Should().BeFalse("the file is gone");
        repository.GetAll().Should().BeEmpty();
    }

    [Fact]
    public void A_taken_name_is_refused_and_damaged_or_newer_files_are_skipped()
    {
        var repository = CreateRepository();
        repository.Save(new PrefixPreset { Id = Guid.NewGuid(), Name = "Review", Content = "A" });

        var duplicate = () => repository.Save(new PrefixPreset { Id = Guid.NewGuid(), Name = "review", Content = "B" });
        duplicate.Should().Throw<ArgumentException>();

        var directory = new AppPaths(Path.Combine(_testDirectory, "files-collector", "FilesCollector.exe"), _testDirectory).PrefixesDirectory;
        File.WriteAllText(Path.Combine(directory, $"{Guid.NewGuid():N}.json"), "{ not json");
        File.WriteAllText(Path.Combine(directory, $"{Guid.NewGuid():N}.json"), $$"""{ "Id": "{{Guid.NewGuid()}}", "SchemaVersion": 99, "Name": "From the future", "Content": "" }""");
        File.WriteAllText(Path.Combine(directory, $"{Guid.NewGuid():N}.json"), "null");

        CreateRepository().GetAll().Select(item => item.Name).Should().Equal("Review");
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private JsonPrefixPresetRepository CreateRepository()
    {
        var executablePath = Path.Combine(_testDirectory, "files-collector", "FilesCollector.exe");
        var paths = new AppPaths(executablePath, _testDirectory);
        return new JsonPrefixPresetRepository(paths, NullLogger<JsonPrefixPresetRepository>.Instance);
    }
}
