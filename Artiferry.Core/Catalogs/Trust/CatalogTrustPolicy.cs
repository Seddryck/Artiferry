using System.Security.Cryptography;

namespace Artiferry.Core;

/// <summary>One explicit trust decision for one configured feed. Signed policies capture only public key bytes.</summary>
public sealed class CatalogTrustPolicy
{
    private CatalogTrustPolicy(string sourceId, CatalogTrustMode mode)
    {
        SourceId = CatalogSignature.NormalizeSourceId(sourceId);
        Mode = mode;
    }

    public string SourceId { get; }

    public CatalogTrustMode Mode { get; }

    internal string? ExpectedSha256 { get; private init; }

    internal SignedFeed? Feed { get; private init; }

    /// <summary>Requires an exact SHA-256 pin expressed as 64 hexadecimal digits.</summary>
    public static CatalogTrustPolicy PinnedSha256(string sourceId, string expectedSha256)
    {
        ArgumentNullException.ThrowIfNull(expectedSha256);
        return new(sourceId, CatalogTrustMode.PinnedSha256) { ExpectedSha256 = CatalogSource.ValidateDigest(expectedSha256) };
    }

    /// <summary>Requires v2 verification against this source's key set and persistent history.</summary>
    public static CatalogTrustPolicy Signed(string sourceId, CatalogSource signature,
        IReadOnlyDictionary<string, RSA> trustedPublicKeys, string stateDirectory, long minimumRevision = 1,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(signature);
        ArgumentNullException.ThrowIfNull(trustedPublicKeys);
        if (signature.ExpectedSha256 is not null)
            throw new ArgumentException("Supply an unpinned signature location for the signed catalog policy.", nameof(signature));
        if (trustedPublicKeys.Count == 0)
            throw new ArgumentException("Configure at least one trusted public key for the source.", nameof(trustedPublicKeys));

        var history = new CatalogHistory(sourceId, stateDirectory, minimumRevision, timeProvider);
        var keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (id, key) in trustedPublicKeys)
        {
            CatalogSignature.ValidateKey(id, key);
            CatalogSignature.ValidateFingerprint(id, key);
            keys.Add(id, key.ExportSubjectPublicKeyInfo());
        }

        return new(sourceId, CatalogTrustMode.Signed) { Feed = new(signature, keys, history) };
    }

    /// <summary>Explicitly permits unauthenticated input for this source.</summary>
    public static CatalogTrustPolicy Unsigned(string sourceId) => new(sourceId, CatalogTrustMode.Unsigned);

    internal sealed record SignedFeed(CatalogSource Signature, IReadOnlyDictionary<string, byte[]> Keys, CatalogHistory History);
}
