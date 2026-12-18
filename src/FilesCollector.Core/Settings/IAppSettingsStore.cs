namespace FilesCollector.Core.Settings;

/// <summary>Stores <see cref="AppSettings"/> between runs.</summary>
public interface IAppSettingsStore
{
    /// <summary>The stored settings; <see cref="AppSettings.Default"/> when there are none or they cannot be read.</summary>
    AppSettings LoadSettings();

    /// <summary>Stores the settings, keeping every other value of the settings file.</summary>
    /// <exception cref="IOException">The settings file could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The settings file could not be written.</exception>
    void SaveSettings(AppSettings settings);
}
