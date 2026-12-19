namespace FilesCollector.Presentation;

/// <summary>An item a path rule is set on: a file or a folder, by its path from the scan root (with <c>/</c>).</summary>
public readonly record struct RuleTarget(string RelativePath, bool IsDirectory);
