using FilesCollector.Core.FileSystem;
using Xunit;
using FilesCollector.Infrastructure.FileSystem;
using FluentAssertions;

namespace FilesCollector.Core.Tests;

public sealed class WindowsFileSystemTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void GetChildren_excludes_the_application_directory_and_sorts_directories_before_files()
    {
        Directory.CreateDirectory(_testDirectory);
        Directory.CreateDirectory(Path.Combine(_testDirectory, "Zulu"));
        Directory.CreateDirectory(Path.Combine(_testDirectory, "alpha"));
        Directory.CreateDirectory(Path.Combine(_testDirectory, "files-collector"));
        File.WriteAllText(Path.Combine(_testDirectory, "zeta.txt"), "zeta");
        File.WriteAllText(Path.Combine(_testDirectory, "Beta.txt"), "beta");
        var fileSystem = new WindowsFileSystem();

        var result = fileSystem.GetChildren(_testDirectory, [Path.Combine(_testDirectory, "files-collector")]);

        result.IsSuccessful.Should().BeTrue();
        result.Entries.Select(entry => entry.Name).Should().Equal("alpha", "Zulu", "Beta.txt", "zeta.txt");
        result.Entries.Should().OnlyContain(entry => entry.Name != "files-collector");
        result.Entries.Take(2).Should().OnlyContain(entry => entry.Kind == EntryKind.Directory);
    }

    [Fact]
    public void GetChildren_returns_a_diagnostic_for_a_missing_directory()
    {
        var fileSystem = new WindowsFileSystem();

        var result = fileSystem.GetChildren(Path.Combine(_testDirectory, "missing"), null);

        result.IsSuccessful.Should().BeFalse();
        result.ErrorCode.Should().Be("directory_not_found");
        result.Entries.Should().BeEmpty();
    }

    [Fact]
    public void GetChildren_lists_hidden_entries_with_their_attributes_and_sizes()
    {
        Directory.CreateDirectory(Path.Combine(_testDirectory, ".git"));
        var hidden = Path.Combine(_testDirectory, ".secret");
        File.WriteAllText(hidden, "12345");
        File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);
        File.WriteAllBytes(Path.Combine(_testDirectory, "empty.bin"), []);

        var result = new WindowsFileSystem().GetChildren(_testDirectory, null);

        result.Entries.Select(entry => entry.Name).Should().Equal(".git", ".secret", "empty.bin");
        result.Entries[0].Should().Match<FileSystemEntry>(entry => entry.Kind == EntryKind.Directory && entry.SizeBytes == null);
        result.Entries[1].Should().Match<FileSystemEntry>(entry => entry.IsHidden && entry.SizeBytes == 5 && entry.IsAccessible);
        result.Entries[2].SizeBytes.Should().Be(0);
    }

    [Fact]
    public void GetEntry_describes_an_entry_exactly_as_the_listing_of_its_folder_does()
    {
        Directory.CreateDirectory(Path.Combine(_testDirectory, "folder"));
        File.WriteAllText(Path.Combine(_testDirectory, "file.txt"), "content");
        var hidden = Path.Combine(_testDirectory, ".hidden");
        File.WriteAllText(hidden, "h");
        File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);
        TryCreateLink(() => Directory.CreateSymbolicLink(Path.Combine(_testDirectory, "folder-link"), Path.Combine(_testDirectory, "folder")));
        TryCreateLink(() => File.CreateSymbolicLink(Path.Combine(_testDirectory, "file-link.txt"), Path.Combine(_testDirectory, "file.txt")));
        TryCreateLink(() => File.CreateSymbolicLink(Path.Combine(_testDirectory, "broken-link.txt"), Path.Combine(_testDirectory, "gone.txt")));
        var fileSystem = new WindowsFileSystem();
        var listed = fileSystem.GetChildren(_testDirectory, null).Entries;

        listed.Should().HaveCountGreaterThanOrEqualTo(3);
        foreach (var entry in listed)
        {
            fileSystem.GetEntry(entry.FullPath).Should().Be(entry, "{0} is read on its own", entry.Name);
            ((IFileSystem)new ListingOnlyFileSystem(fileSystem)).GetEntry(entry.FullPath).Should().Be(entry, "the default implementation lists the parent");
        }

        listed.Where(entry => entry.Name.Contains("link", StringComparison.Ordinal)).Should().OnlyContain(entry => entry.IsReparsePoint);
    }

    [Fact]
    public void GetEntry_returns_nothing_for_what_does_not_exist()
    {
        Directory.CreateDirectory(_testDirectory);
        var fileSystem = new WindowsFileSystem();
        IFileSystem listingOnly = new ListingOnlyFileSystem(fileSystem);

        foreach (var path in new[] { Path.Combine(_testDirectory, "missing.txt"), Path.Combine(_testDirectory, "missing", "child.txt") })
        {
            fileSystem.GetEntry(path).Should().BeNull();
            listingOnly.GetEntry(path).Should().BeNull();
        }
    }

    [Fact]
    public void GetEntry_by_default_prefers_the_exact_name_in_a_case_sensitive_folder()
    {
        Directory.CreateDirectory(_testDirectory);
        File.WriteAllText(Path.Combine(_testDirectory, "Readme.md"), "1");
        File.WriteAllText(Path.Combine(_testDirectory, "README.md"), "22");
        IFileSystem listingOnly = new ListingOnlyFileSystem(new WindowsFileSystem());
        var isCaseSensitive = Directory.GetFiles(_testDirectory).Length == 2;

        foreach (var name in new[] { "Readme.md", "README.md" })
        {
            var entry = listingOnly.GetEntry(Path.Combine(_testDirectory, name));
            entry.Should().NotBeNull();
            if (isCaseSensitive)
            {
                entry!.Name.Should().Be(name);
            }
        }

        listingOnly.GetEntry(Path.Combine(_testDirectory, "readme.MD")).Should().NotBeNull("a name in another case still finds the entry, as on Windows");
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private static void TryCreateLink(Action create)
    {
        try
        {
            create();
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            // Windows without developer mode does not let a user create links; the other entries are still checked.
        }
    }

    /// <summary>Only lists folders, so <see cref="IFileSystem.GetEntry"/> uses its default implementation.</summary>
    private sealed class ListingOnlyFileSystem(IFileSystem inner) : IFileSystem
    {
        public DirectoryReadResult GetChildren(string directoryPath, IReadOnlyCollection<string>? excludedDirectories) => inner.GetChildren(directoryPath, excludedDirectories);
    }
}
