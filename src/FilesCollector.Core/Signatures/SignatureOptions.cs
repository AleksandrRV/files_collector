namespace FilesCollector.Core.Signatures;

/// <summary>How signatures are extracted; part of the preset (<see cref="Presets.ScanOptions.SignaturesIncludePrivateMembers"/>).</summary>
/// <param name="IncludePrivateMembers">
/// Whether private members are shown too. Off: what other code can use — public, protected
/// and internal declarations, by the language's defaults for declarations without an access
/// modifier.
/// </param>
public sealed record SignatureOptions(bool IncludePrivateMembers = false)
{
    public static SignatureOptions Default { get; } = new();
}
