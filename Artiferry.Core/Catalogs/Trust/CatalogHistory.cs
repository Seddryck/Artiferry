namespace Artiferry.Core;

/// <summary>Tracks the highest accepted v2 payload for one publisher, independently of its signing key.</summary>
public sealed class CatalogHistory
{
    private readonly CatalogRevisionStore store;
    private readonly string directory;

    public CatalogHistory(string sourceId, string stateDirectory, long minimumRevision = 1, TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minimumRevision);
        SourceId = CatalogSignature.NormalizeSourceId(sourceId);
        MinimumRevision = minimumRevision;
        Clock = timeProvider ?? TimeProvider.System;
        directory = DirectoryPaths.Normalize(stateDirectory);
        store = new(directory, SourceId, publisher: false);
    }

    public string SourceId { get; }

    public long MinimumRevision { get; }

    internal TimeProvider Clock { get; }

    /// <summary>Checks a verified candidate without creating files or advancing the accepted revision.</summary>
    public async Task CheckAsync(VerifiedCatalogClaims claims, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(claims);
        CatalogRevisionStore.Entry? current;
        try
        {
            current = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DirectoryNotFoundException) when (!File.Exists(directory))
        {
            current = null;
        }

        Validate(claims, current);
    }

    /// <summary>Rechecks the candidate under the write lock and records it only if newer.</summary>
    public async Task AcceptAsync(VerifiedCatalogClaims claims, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(claims);
        await using var lease = await store.LockAsync(cancellationToken).ConfigureAwait(false);
        var current = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        Validate(claims, current);
        if (current?.Revision != claims.Revision)
            await store.SaveAsync(claims.Revision, claims.PayloadDigest, cancellationToken).ConfigureAwait(false);
    }

    private void Validate(VerifiedCatalogClaims claims, CatalogRevisionStore.Entry? current)
    {
        if (claims.SourceId != SourceId)
            throw new InvalidDataException($"The verified catalog belongs to a different source than '{SourceId}'.");
        if (claims.ExpiresAt is { } expiry && expiry <= Clock.GetUtcNow())
            throw new InvalidDataException($"The catalog for '{SourceId}' has expired.");

        var floor = Math.Max(MinimumRevision, current?.Revision ?? 0);
        if (claims.Revision < floor)
            throw new InvalidDataException($"Catalog '{SourceId}' revision {claims.Revision} is below the required revision {floor}.");
        if (current?.Revision == claims.Revision && current.PayloadDigest != claims.PayloadDigest)
            throw new InvalidDataException($"Catalog '{SourceId}' revision {claims.Revision} conflicts with the accepted payload.");
    }
}
