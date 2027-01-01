namespace Artiferry.Core;

public sealed partial class CatalogReader
{
    /// <summary>Checks feeds and validates the combined listing before accepting signed histories independently.</summary>
    public async Task<CompositeCatalog> OpenCompositeAsync(
        IEnumerable<CatalogFeed> feeds,
        Func<string, IReadOnlyList<CatalogProvenance>, string>? resolveConflict = null,
        Action<CompositeCatalog>? validate = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(feeds);
        var candidates = new List<CatalogCandidate>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var unavailable = new List<string>();
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var feed in feeds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(feed);
            ArgumentNullException.ThrowIfNull(feed.Policy);
            var id = feed.Policy.SourceId;
            if (!ids.Add(id))
                throw new ArgumentException($"Duplicate catalog source '{id}'.", nameof(feeds));

            try
            {
                candidates.Add(await CheckAsync(feed.Source, feed.Policy, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception error) when (feed.Optional && error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                unavailable.Add(id);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var publishers = new Dictionary<string, CatalogSnapshot>(StringComparer.Ordinal);
        var owners = candidates.SelectMany(candidate => candidate.Catalog.Artifacts
            .Select(entry => entry.Artifact).Distinct(StringComparer.Ordinal)
            .Select(id => (Id: id, Candidate: candidate)));
        foreach (var group in owners.GroupBy(item => item.Id, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var options = group.Select(item => item.Candidate).ToArray();
            var selected = options[0];
            if (options.Length > 1)
            {
                var sources = options.Select(item => item.Provenance).ToArray();
                var choice = resolveConflict?.Invoke(group.Key, Array.AsReadOnly(sources));
                selected = options.FirstOrDefault(item => item.Provenance.SourceId == choice)
                    ?? throw new InvalidDataException($"Artifact '{group.Key}' requires a choice between publishers: "
                        + string.Join(", ", sources.Select(source => source.SourceId)));
            }

            publishers.Add(group.Key, new(selected.Catalog, selected.Provenance));
        }

        var result = new CompositeCatalog(publishers, unavailable.AsReadOnly());
        validate?.Invoke(result);
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var candidate in candidates)
            await candidate.AcceptAsync(cancellationToken).ConfigureAwait(false);

        return result;
    }
}
