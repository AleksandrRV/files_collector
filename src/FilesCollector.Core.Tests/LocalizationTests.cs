using System.Globalization;
using FilesCollector.Core.Localization;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Secrets;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>Which language the interface follows: the setting, or the language of Windows.</summary>
public sealed class UiCultureTests
{
    [Theory]
    [InlineData("", "ru-RU", "ru")]
    [InlineData("", "ru", "ru")]
    [InlineData("", "en-US", "en")]
    [InlineData("", "de-DE", "en")]
    [InlineData("", "uk-UA", "en")]
    [InlineData(null, "ru-RU", "ru")]
    [InlineData("en", "ru-RU", "en")]
    [InlineData("ru", "en-US", "ru")]
    [InlineData(" RU ", "en-US", "ru")]
    [InlineData("fr", "ru-RU", "ru")]
    public void The_setting_wins_and_otherwise_Russian_Windows_gives_Russian(string? setting, string windows, string expected)
    {
        UiCulture.Resolve(setting, CultureInfo.GetCultureInfo(windows)).Should().Be(expected);
    }

    [Fact]
    public void Only_English_and_Russian_are_offered()
    {
        UiCulture.SupportedLanguages.Should().Equal("en", "ru");
        var act = () => UiCulture.Set("de");
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Every_secret_rule_has_a_description_for_the_interface()
    {
        SecretDetector.RuleIds.Where(id => SecretDetector.DescribeRule(id) is null).Should().BeEmpty();
    }

    [Fact]
    public void A_missing_text_shows_its_key_and_lines_use_the_line_break_of_the_system()
    {
        LocalizedText.TryGet(CoreText.Resources, "NoSuchText").Should().BeNull();
        LocalizedText.Get(CoreText.Resources, "NoSuchText").Should().Be("NoSuchText");
        CoreText.ScanRootAdvice.Should().NotContain("\\n");
    }
}

/// <summary>
/// The messages of Core in Russian. They change the language of the whole process, so they run
/// alone (see <see cref="InterfaceLanguageTestGroup"/>).
/// </summary>
[Collection(InterfaceLanguageTestGroup.Name)]
public sealed class CoreTextsInRussianTests : IDisposable
{
    public CoreTextsInRussianTests()
    {
        UiCulture.Set(UiCulture.Russian);
    }

    public void Dispose()
    {
        UiCulture.Set(UiCulture.English);
    }

    [Fact]
    public void Messages_of_Core_follow_the_interface_language_and_rules_keep_English_descriptions()
    {
        PresetNameValidator.Validate(string.Empty, []).Should().MatchRegex("[А-Яа-я]");
        LegacyTextEncodings.Options.Select(option => option.DisplayName).Should().OnlyContain(name => name.Length > 0);
        LegacyTextEncodings.Options[0].DisplayName.Should().MatchRegex("[А-Яа-я]");

        var match = SecretDetector.CheckName(".env").Should().ContainSingle().Subject;
        SecretDetector.DescribeRule(match.RuleId).Should().MatchRegex("[А-Яа-я]", "the interface describes a finding in its language");
        match.Description.Should().NotMatchRegex("[А-Яа-я]", "the manifest and the logs keep English");
    }

    [Fact]
    public void Plural_texts_use_the_three_Russian_forms()
    {
        CoreText.ImportFileInvalid(1).Should().NotBe(CoreText.ImportFileInvalid(2).Replace("2", "1", StringComparison.Ordinal));
        CoreText.ImportFileInvalid(2).Should().NotBe(CoreText.ImportFileInvalid(5).Replace("5", "2", StringComparison.Ordinal));
        CoreText.ImportFileInvalid(21).Should().Be(CoreText.ImportFileInvalid(1).Replace("1", "21", StringComparison.Ordinal));
        CoreText.ImportFileInvalid(12).Should().Be(CoreText.ImportFileInvalid(5).Replace("5", "12", StringComparison.Ordinal));
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class InterfaceLanguageTestGroup
{
    public const string Name = "Interface language";
}
