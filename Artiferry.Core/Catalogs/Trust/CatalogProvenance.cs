namespace Artiferry.Core;

/// <summary>Identifies the catalog publisher and snapshot independently of the artifact download location.</summary>
public sealed record CatalogProvenance(
    string SourceId,
    CatalogTrustMode TrustMode,
    string CatalogDigest,
    string? KeyId = null,
    string? KeyFingerprint = null,
    long? Revision = null,
    DateTimeOffset? ExpiresAt = null) : IArtifactMetadata;
