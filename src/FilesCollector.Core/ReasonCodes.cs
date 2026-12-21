namespace FilesCollector.Core;

/// <summary>
/// Codes that explain why a file is excluded or listed without content, or why reading it
/// failed. They appear in the plan, in the report index and metadata blocks, and in the
/// manifest (status, reason, diagnostics), so they are part of the report format: never
/// change an existing value.
/// </summary>
public static class ReasonCodes
{
    // Decided by the planner.
    public const string VcsMetadata = "vcs_metadata";
    public const string ExcludedPattern = "excluded_pattern";
    public const string NotIncludedPattern = "not_included_pattern";
    public const string HiddenFile = "hidden_file";
    public const string SystemFile = "system_file";
    public const string ExtensionDisabled = "extension_disabled";
    public const string FileUnavailable = "file_unavailable";
    public const string FileLink = "file_link";
    public const string SizeLimit = "size_limit";
    public const string BinaryExtension = "binary_extension";
    public const string BinaryFile = "binary_file";

    /// <summary>Excluded by a path rule or the default mode (no filter applied).</summary>
    public const string CollectionModeExcluded = "collection_mode_excluded";

    /// <summary>Listed by a path rule, an extension rule or the default mode.</summary>
    public const string ContentOmitted = "content_omitted";

    // Decided while the report is written.
    public const string ReadFailed = "read_failed";
    public const string AccessDenied = "access_denied";
    public const string DecodeFailed = "decode_failed";
    public const string SignatureExtractorUnavailable = "signature_extractor_unavailable";
    public const string SignatureExtractionFailed = "signature_extraction_failed";
    public const string SignatureSyntaxWarning = "signature_syntax_warning";
    public const string SignatureEmpty = "signature_empty";

    // Decided before an export, by the user.

    /// <summary>The file probably holds a secret, and the user chose to leave it out (see <see cref="Secrets.SecretDetector"/>).</summary>
    public const string PossibleSecret = "possible_secret";

    // Decided while the ZIP archive is written.
    public const string InvalidPath = "invalid_path";

    // Directory listing errors (tree and inventory).
    public const string DirectoryNotFound = "directory_not_found";
    public const string DirectoryReadFailed = "directory_read_failed";

    /// <summary>A sentence for the user explaining <paramref name="code"/>.</summary>
    public static string Describe(string? code)
    {
        return code switch
        {
            BinaryFile => "The file contains binary data.",
            PossibleSecret => "The file probably holds a secret and was left out before the export.",
            ReadFailed => "The file could not be read.",
            AccessDenied => "Access to the file was denied.",
            DecodeFailed => "The text encoding could not be decoded.",
            SizeLimit => "The file exceeds the configured size limit.",
            ExtensionDisabled => "The file extension is disabled by the active preset.",
            ExcludedPattern => "The file matches an exclusion pattern.",
            NotIncludedPattern => "The file does not match an inclusion pattern.",
            HiddenFile => "The file is hidden and hidden files are disabled.",
            SystemFile => "The file is a system file and system files are disabled.",
            SignatureExtractorUnavailable => "No signature extractor is available for this file.",
            SignatureExtractionFailed => "The signature extractor could not process the file.",
            SignatureSyntaxWarning => "Signatures were extracted from a file with syntax errors.",
            SignatureEmpty => "The file declares nothing the signatures show (no visible declarations).",
            VcsMetadata => "Version-control metadata (.git, .svn, .hg, .bzr) is always excluded.",
            FileUnavailable => "The file was not accessible when the inventory was built.",
            FileLink => "The file is a symbolic link or another reparse point; its content is read only when following reparse points is enabled.",
            BinaryExtension => "The file extension is a known binary format.",
            ContentOmitted => "The content was omitted by the collection mode.",
            CollectionModeExcluded => UnknownCodeDescription,
            DirectoryNotFound => "The folder no longer exists.",
            DirectoryReadFailed => "The folder could not be read.",
            InvalidPath => "The path cannot be stored safely in an archive.",
            _ => UnknownCodeDescription
        };
    }

    private const string UnknownCodeDescription = "The file was omitted by the active collection policy.";
}
