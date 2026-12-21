namespace FilesCollector.Core.Settings;

public interface IAppSessionStore
{
    /// <summary>The most scan roots remembered in <see cref="GetRecentRoots"/>.</summary>
    public const int MaxRecentRoots = 10;

    Guid? GetLastPresetId();

    void SetLastPresetId(Guid presetId);

    /// <summary>The scan roots opened recently, the latest first (at most <see cref="MaxRecentRoots"/>).</summary>
    IReadOnlyList<string> GetRecentRoots();

    /// <summary>Replaces the list of recent scan roots (the latest first); failing to store it is not an error.</summary>
    void SetRecentRoots(IReadOnlyList<string> roots);
}
