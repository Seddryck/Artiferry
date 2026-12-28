using System.Security.Cryptography;

namespace Artiferry.Core;

/// <summary>Reserves durable per-source revisions before signing. The caller owns the signing key.</summary>
public sealed class CatalogPublisher
{
    private readonly CatalogRevisionStore store;
    private readonly RSA signingKey;
    private readonly string keyId;
    private readonly string sourceId;

    public CatalogPublisher(string sourceId, RSA signingKey, string stateDirectory, string? keyId = null)
    {
        this.sourceId = CatalogSignature.NormalizeSourceId(sourceId);
        this.keyId = keyId ?? CatalogSignature.DeriveKeyId(signingKey);
        CatalogSignature.ValidateKey(this.keyId, signingKey);
        CatalogSignature.ValidateFingerprint(this.keyId, signingKey);
        this.signingKey = signingKey;
        store = new(stateDirectory, this.sourceId, publisher: true);
    }

    /// <summary>Signs the supplied bytes. A failed signing attempt never rolls back a reservation.</summary>
    public async Task<CatalogPublication> SignAsync(ReadOnlyMemory<byte> catalog, DateTimeOffset? expiresAt = null,
        CancellationToken cancellationToken = default)
    {
        long revision;
        await using (await store.LockAsync(cancellationToken).ConfigureAwait(false))
        {
            var previous = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
            revision = checked((previous?.Revision ?? 0) + 1);
            await store.SaveAsync(revision, null, cancellationToken).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var signature = CatalogSignature.Sign(catalog.Span, keyId, signingKey, sourceId, revision, expiresAt);
        return new(signature, sourceId, keyId, revision, expiresAt?.ToUniversalTime());
    }
}
