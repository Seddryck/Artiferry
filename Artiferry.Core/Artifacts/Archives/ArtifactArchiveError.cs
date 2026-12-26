namespace Artiferry.Core;

public enum ArtifactArchiveError
{
    DigestMismatch,
    InvalidZip,
    UnsafeEntry,
    ConflictingEntries,
}
