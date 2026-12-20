namespace FilesCollector.Core.Signatures;

/// <summary>Extracts the signatures of one kind of source file (the "Signatures" mode).</summary>
public interface ISignatureExtractor
{
    /// <param name="extension">The extension of the file, with the dot.</param>
    bool CanHandle(string extension);

    /// <summary>The signatures of a file; never throws for bad input, a failure is a result.</summary>
    /// <param name="path">The path of the file (for messages).</param>
    /// <param name="source">The text of the file, lines ending in "\n".</param>
    /// <param name="options">What to show; extractors that know no visibility ignore it.</param>
    SignatureExtractionResult Extract(string path, string source, SignatureOptions options);
}
