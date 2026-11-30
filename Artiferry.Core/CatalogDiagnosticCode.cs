namespace Artiferry.Core;

public enum CatalogDiagnosticCode
{
    FileNotFound,
    ResourceNotFound,
    HttpFailure,
    RequestTimeout,
    ReadFailed,
    DigestMismatch,
    MalformedJson,
    UnsupportedFormatVersion,
    InvalidDocument,
}
