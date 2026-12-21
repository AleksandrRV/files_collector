namespace FilesCollector.Presentation;

/// <summary>The theme the user chose: follow Windows (the default), always light, or always dark.</summary>
public enum ThemePreference
{
    System,
    Light,
    Dark
}

/// <summary>The palette the window shows.</summary>
public enum ThemeVariant
{
    Light,
    Dark,

    /// <summary>Windows high contrast is on: the colors the user chose in Windows are used, whatever the preference.</summary>
    HighContrast
}

/// <summary>
/// Which palette to show, and how the choice is stored (<c>theme.txt</c> in the data folder:
/// <c>system</c>, <c>light</c> or <c>dark</c>; an empty or unknown value means <c>system</c>).
/// </summary>
public static class ThemeSelection
{
    /// <summary>
    /// The palette for <paramref name="preference"/>. High contrast wins over everything: it
    /// is an accessibility setting of Windows, and the user's colors must not be replaced.
    /// </summary>
    public static ThemeVariant Resolve(ThemePreference preference, bool windowsAppsUseDarkTheme, bool highContrast)
    {
        if (highContrast)
        {
            return ThemeVariant.HighContrast;
        }

        return preference switch
        {
            ThemePreference.Light => ThemeVariant.Light,
            ThemePreference.Dark => ThemeVariant.Dark,
            _ => windowsAppsUseDarkTheme ? ThemeVariant.Dark : ThemeVariant.Light
        };
    }

    /// <summary>The stored value; anything else (no file, an empty or edited file) means following Windows.</summary>
    public static ThemePreference Parse(string? stored)
    {
        return stored?.Trim().ToUpperInvariant() switch
        {
            "LIGHT" => ThemePreference.Light,
            "DARK" => ThemePreference.Dark,
            _ => ThemePreference.System
        };
    }

    public static string Format(ThemePreference preference)
    {
        return preference switch
        {
            ThemePreference.Light => "light",
            ThemePreference.Dark => "dark",
            _ => "system"
        };
    }

    /// <summary>
    /// Whether Windows asks apps for the dark theme: the registry value
    /// <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme</c>
    /// is 0. A missing or unreadable value means light (Windows 10 before 1809 has none).
    /// </summary>
    public static bool AppsUseDarkTheme(object? appsUseLightThemeValue)
    {
        return appsUseLightThemeValue is int value && value == 0;
    }

    /// <summary>
    /// The DWM attribute that darkens the title bar on this Windows build, or 0 where there is
    /// none: 20 (<c>DWMWA_USE_IMMERSIVE_DARK_MODE</c>) from build 18985 (Windows 10 2004), 19
    /// on builds 17763–18984 (Windows 10 1809–1909), none before (the title bar stays light).
    /// </summary>
    public static int DarkTitleBarAttribute(Version windowsVersion)
    {
        ArgumentNullException.ThrowIfNull(windowsVersion);
        if (windowsVersion.Major < 10)
        {
            return 0;
        }

        return windowsVersion.Major > 10 || windowsVersion.Build >= 18985 ? 20 : windowsVersion.Build >= 17763 ? 19 : 0;
    }
}
