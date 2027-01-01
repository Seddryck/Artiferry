using System.Security.Cryptography;

namespace Artiferry.Core;

public sealed partial class CatalogReader
{
    /// <summary>Checks and accepts a snapshot in one operation when no additional host validation is needed.</summary>
    public async Task<CatalogSnapshot> OpenAsync(CatalogSource source, CatalogTrustPolicy policy,
        CancellationToken cancellationToken = default)
    {
        var candidate = await CheckAsync(source, policy, cancellationToken).ConfigureAwait(false);
        return await candidate.AcceptAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Fetches once, verifies and parses the same bytes, leaving acceptance to the host.</summary>
    public async Task<CatalogCandidate> CheckAsync(CatalogSource source, CatalogTrustPolicy policy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(policy);
        if (source.ExpectedSha256 is { } pin && pin != policy.ExpectedSha256)
            throw new ArgumentException("The catalog source pin conflicts with the configured trust policy.", nameof(source));

        var (input, failure) = await FetchAsync(source, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
            throw new CatalogReadException(failure);

        var hash = Convert.ToHexString(SHA256.HashData(input.Span)).ToLowerInvariant();
        var integrity = CatalogIntegrity.NotConfigured;
        VerifiedCatalogClaims? claims = null;
        switch (policy.Mode)
        {
            case CatalogTrustMode.PinnedSha256:
                if (hash != policy.ExpectedSha256)
                {
                    throw new CatalogReadException(new(source, CatalogInspectionStatus.IntegrityCheckFailed,
                        CatalogIntegrity.Mismatch, CatalogDiagnosticCode.DigestMismatch));
                }

                integrity = CatalogIntegrity.Verified;
                break;
            case CatalogTrustMode.Signed:
                claims = await VerifyAsync(input, policy.Feed!, cancellationToken).ConfigureAwait(false);
                integrity = CatalogIntegrity.Verified;
                break;
            case CatalogTrustMode.Unsigned:
                break;
            default:
                throw new ArgumentException("Unknown catalog trust mode.", nameof(policy));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var catalog = GetCatalog(Parse(source, input, integrity));
        var provenance = new CatalogProvenance(policy.SourceId, policy.Mode, "sha256:" + hash,
            claims?.KeyId, claims?.KeyFingerprint, claims?.Revision, claims?.ExpiresAt);
        return new(new(catalog, provenance), policy.Feed?.History, claims);
    }

    private async Task<VerifiedCatalogClaims> VerifyAsync(ReadOnlyMemory<byte> input, CatalogTrustPolicy.SignedFeed feed,
        CancellationToken token)
    {
        var (signature, failure) = await FetchAsync(feed.Signature, token).ConfigureAwait(false);
        if (failure is not null)
            throw new IOException($"Cannot read the detached signature for '{feed.History.SourceId}' ({failure.DiagnosticCode}).");

        var verified = CatalogSignature.Verify(input.Span, signature, feed.Keys, feed.History);
        if (verified.Claims is not { } claims)
            throw new InvalidDataException($"Catalog '{feed.History.SourceId}' signature verification failed ({verified.Status}).");

        await feed.History.CheckAsync(claims, token).ConfigureAwait(false);
        return claims;
    }
}
