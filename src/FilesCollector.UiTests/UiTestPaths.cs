using System.Reflection;

namespace FilesCollector.UiTests;

/// <summary>Where the application under test is and where screenshots and failure details go.</summary>
internal static class UiTestPaths
{
    /// <summary>
    /// The build output of FilesCollector.App for the configuration of these tests
    /// (FC_UI_APP_DIR replaces it, for example to test an unpacked portable build).
    /// </summary>
    public static string AppOutputDirectory { get; } = Environment.GetEnvironmentVariable("FC_UI_APP_DIR") is { Length: > 0 } directory
        ? Path.GetFullPath(directory)
        : Path.GetFullPath(Metadata("AppOutputDirectory"));

    /// <summary>artifacts\ui-screenshots in the project folder (FC_UI_SCREENSHOTS replaces it).</summary>
    public static string ScreenshotDirectory { get; } = Environment.GetEnvironmentVariable("FC_UI_SCREENSHOTS") is { Length: > 0 } directory
        ? Path.GetFullPath(directory)
        : Path.Combine(Path.GetFullPath(Metadata("RepositoryRoot")), "artifacts", "ui-screenshots");

    /// <summary>artifacts\ui-test-results: the log and a screenshot of a test that failed.</summary>
    public static string FailureDirectory { get; } = Path.Combine(Path.GetFullPath(Metadata("RepositoryRoot")), "artifacts", "ui-test-results");

    private static string Metadata(string key)
    {
        return typeof(UiTestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => attribute.Key == key).Value
            ?? throw new InvalidOperationException($"The assembly metadata '{key}' is missing.");
    }
}
