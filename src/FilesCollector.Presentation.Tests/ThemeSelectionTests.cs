using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>Step 23: which palette is shown, how the choice is stored, and when the title bar can be dark.</summary>
public sealed class ThemeSelectionTests
{
    [Theory]
    [InlineData(ThemePreference.System, false, false, ThemeVariant.Light)]
    [InlineData(ThemePreference.System, true, false, ThemeVariant.Dark)]
    [InlineData(ThemePreference.Light, true, false, ThemeVariant.Light)]
    [InlineData(ThemePreference.Dark, false, false, ThemeVariant.Dark)]
    [InlineData(ThemePreference.Dark, true, true, ThemeVariant.HighContrast)]
    [InlineData(ThemePreference.Light, false, true, ThemeVariant.HighContrast)]
    [InlineData(ThemePreference.System, true, true, ThemeVariant.HighContrast)]
    public void High_contrast_wins_then_the_choice_then_Windows(ThemePreference preference, bool windowsDark, bool highContrast, ThemeVariant expected)
    {
        ThemeSelection.Resolve(preference, windowsDark, highContrast).Should().Be(expected);
    }

    [Theory]
    [InlineData("dark", ThemePreference.Dark)]
    [InlineData(" Light\r\n", ThemePreference.Light)]
    [InlineData("system", ThemePreference.System)]
    [InlineData("", ThemePreference.System)]
    [InlineData(null, ThemePreference.System)]
    [InlineData("purple", ThemePreference.System)]
    public void The_stored_choice_is_read_leniently(string? stored, ThemePreference expected)
    {
        // theme.txt of earlier versions holds "dark", "light" or nothing (follow Windows).
        ThemeSelection.Parse(stored).Should().Be(expected);
    }

    [Theory]
    [InlineData(ThemePreference.System)]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    public void A_stored_choice_reads_back_the_same(ThemePreference preference)
    {
        ThemeSelection.Parse(ThemeSelection.Format(preference)).Should().Be(preference);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(null, false)]
    [InlineData("0", false)]
    public void Windows_asks_for_the_dark_theme_only_with_AppsUseLightTheme_0(object? value, bool expected)
    {
        ThemeSelection.AppsUseDarkTheme(value).Should().Be(expected);
    }

    [Theory]
    [InlineData(10, 0, 14393, 0)]
    [InlineData(10, 0, 17134, 0)]
    [InlineData(10, 0, 17763, 19)]
    [InlineData(10, 0, 18363, 19)]
    [InlineData(10, 0, 18985, 20)]
    [InlineData(10, 0, 19045, 20)]
    [InlineData(10, 0, 22631, 20)]
    [InlineData(10, 0, 26100, 20)]
    [InlineData(6, 3, 9600, 0)]
    public void The_title_bar_attribute_matches_the_Windows_build(int major, int minor, int build, int expected)
    {
        // Windows 10 1607/1803: no dark title bar; 1809–1909: attribute 19; 2004 and Windows 11: 20.
        ThemeSelection.DarkTitleBarAttribute(new Version(major, minor, build)).Should().Be(expected);
    }
}
