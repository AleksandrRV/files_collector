namespace FilesCollector.Core.Tests;

/// <summary>
/// The time limits of the speed tests. A coverage run (<c>run-tests.bat --coverage</c> sets
/// <c>FC_COVERAGE=1</c>) counts every line it executes, which makes the code several times
/// slower; the limits are then 20 times larger and catch only a hang, not a slowdown.
/// </summary>
/// <remarks>The same file is compiled into the Presentation tests.</remarks>
internal static class TimeBudget
{
    public const int CoverageFactor = 20;

    /// <summary>Whether this run collects code coverage.</summary>
    public static bool IsCoverageRun { get; } = Environment.GetEnvironmentVariable("FC_COVERAGE") == "1";

    /// <summary><paramref name="limit"/>, or 20 times more in a coverage run.</summary>
    public static TimeSpan Of(TimeSpan limit)
    {
        return IsCoverageRun ? limit * CoverageFactor : limit;
    }

    /// <summary><paramref name="milliseconds"/>, or 20 times more in a coverage run.</summary>
    public static double Milliseconds(double milliseconds)
    {
        return IsCoverageRun ? milliseconds * CoverageFactor : milliseconds;
    }
}
