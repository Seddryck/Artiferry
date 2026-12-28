namespace Artiferry.Core;

/// <summary>Immutable snapshot identity produced by successful v2 signature verification.</summary>
public sealed class VerifiedCatalogClaims
{
    internal VerifiedCatalogClaims(string sourceId, string keyId, string keyFingerprint, long revision,
        DateTimeOffset? expiresAt, string payloadDigest)
    {
        SourceId = sourceId;
        KeyId = keyId;
        KeyFingerprint = keyFingerprint;
        Revision = revision;
        ExpiresAt = expiresAt;
        PayloadDigest = payloadDigest;
    }

    public string SourceId { get; }

    public string KeyId { get; }

    public string KeyFingerprint { get; }

    public long Revision { get; }

    public DateTimeOffset? ExpiresAt { get; }

    /// <summary>Gets the identity of the framed payload, excluding the randomized signature.</summary>
    /// <value>A SHA-256 digest with a sha256: prefix.</value>
    public string PayloadDigest { get; }
}
