namespace FilesCollector.Core.Presets;

/// <summary>Which ignore files a preset applies.</summary>
public enum GitIgnoreMode
{
    /// <summary>
    /// The .gitignore files of the scan root and its folders, the .gitignore files of the
    /// folders above the root up to the top of its Git repository, and
    /// <c>.git/info/exclude</c> of that repository. Found again for every root.
    /// </summary>
    Auto,

    /// <summary>One file chosen by the user (<see cref="ScanOptions.GitIgnorePath"/>).</summary>
    Custom,

    /// <summary>No ignore file is applied.</summary>
    Off
}
