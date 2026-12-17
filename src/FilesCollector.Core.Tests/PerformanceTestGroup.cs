using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>Timing tests run alone, after the others, so that parallel tests do not distort the time.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PerformanceTestGroup
{
    public const string Name = "Performance";
}
