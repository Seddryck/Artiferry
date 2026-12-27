namespace Artiferry.Core;

public sealed record MirrorSelection(string Artifact, string Version)
{
    /// <summary>Gets the HTTPS ZIP source to use for this selection only.</summary>
    /// <value>A source matching the catalog entry, or null to use normal catalog source resolution.</value>
    public ArtifactSource? Source { get; init; }

    internal ArtifactSource ResolveSource(ArtifactEntry entry, ArtifactSourceOptions.Configuration configuration)
    {
        if (Source is null)
            return configuration.Resolve(entry);

        if (Source.Kind != ArtifactSourceKind.HttpsZip || Source.Artifact != entry.Artifact || Source.Version != entry.Version
            || !string.Equals(Source.ArchiveDigest, entry.ArchiveDigest, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"The HTTPS ZIP source must match '{entry.Artifact}' version '{entry.Version}' and its catalog archive digest.", nameof(Source));
        }

        return Source;
    }
}
