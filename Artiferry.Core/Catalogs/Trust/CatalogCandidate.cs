namespace Artiferry.Core;

/// <summary>A checked snapshot available for host validation before acceptance.</summary>
public sealed class CatalogCandidate
{
    private readonly CatalogSnapshot snapshot;
    private readonly CatalogHistory? history;
    private readonly VerifiedCatalogClaims? claims;

    internal CatalogCandidate(CatalogSnapshot snapshot, CatalogHistory? history, VerifiedCatalogClaims? claims)
    {
        this.snapshot = snapshot;
        this.history = history;
        this.claims = claims;
    }

    public Catalog Catalog => snapshot.Catalog;

    public CatalogProvenance Provenance => snapshot.Provenance;

    /// <summary>Commits signed history after a fresh check and returns the original parsed snapshot.</summary>
    public async Task<CatalogSnapshot> AcceptAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (history is not null)
            await history.AcceptAsync(claims!, cancellationToken).ConfigureAwait(false);
        return snapshot;
    }
}
