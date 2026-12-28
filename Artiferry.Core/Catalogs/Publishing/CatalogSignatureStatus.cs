namespace Artiferry.Core;

public enum CatalogSignatureStatus
{
    Valid,
    MalformedSignature,
    UnknownKey,
    InvalidSignature,
    SourceMismatch,
    RevisionTooLow,
    Expired,
}
