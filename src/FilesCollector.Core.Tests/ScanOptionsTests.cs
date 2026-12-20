using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

public sealed class ScanOptionsTests
{
    [Fact]
    public void Clone_copies_every_option_and_shares_no_list()
    {
        var original = new ScanOptions
        {
            IncludeAllExtensions = false,
            IncludeHidden = true,
            IncludeSystem = true,
            FollowReparsePoints = true,
            MaxFileSizeBytes = 1234,
            BinaryFileMode = CollectionMode.Excluded,
            IncludePatterns = ["src/**"],
            ExcludePatterns = ["*.log"],
            RedactRootPath = true,
            IncludeFileMetadataBlocks = false,
            SignaturesIncludePrivateMembers = true,
            InventoryRefreshMinutes = 30,
            GitIgnoreMode = GitIgnoreMode.Custom,
            GitIgnorePath = @"C:\Project\.gitignore",
            LegacyTextCodePage = 1251
        };

        var copy = original.Clone();

        copy.Should().NotBeSameAs(original);
        copy.Should().BeEquivalentTo(original);
        copy.IncludePatterns.Should().NotBeSameAs(original.IncludePatterns);
        copy.ExcludePatterns.Should().NotBeSameAs(original.ExcludePatterns);
        copy.IncludePatterns.Add("docs/**");
        original.IncludePatterns.Should().Equal("src/**");
    }

    [Fact]
    public void Every_option_is_set_in_the_clone_test()
    {
        // When an option is added, the test above must set it to a non-default value.
        var defaults = new ScanOptions();
        var properties = typeof(ScanOptions).GetProperties().Where(property => property.CanWrite);

        properties.Select(property => property.Name).Should().BeEquivalentTo(
            nameof(ScanOptions.IncludeAllExtensions),
            nameof(ScanOptions.IncludeHidden),
            nameof(ScanOptions.IncludeSystem),
            nameof(ScanOptions.FollowReparsePoints),
            nameof(ScanOptions.MaxFileSizeBytes),
            nameof(ScanOptions.BinaryFileMode),
            nameof(ScanOptions.IncludePatterns),
            nameof(ScanOptions.ExcludePatterns),
            nameof(ScanOptions.RedactRootPath),
            nameof(ScanOptions.IncludeFileMetadataBlocks),
            nameof(ScanOptions.SignaturesIncludePrivateMembers),
            nameof(ScanOptions.InventoryRefreshMinutes),
            nameof(ScanOptions.GitIgnoreMode),
            nameof(ScanOptions.GitIgnorePath),
            nameof(ScanOptions.LegacyTextCodePage));
        defaults.Clone().Should().BeEquivalentTo(defaults);
    }
}
