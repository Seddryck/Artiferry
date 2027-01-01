namespace Artiferry.Core;

/// <summary>A listing that keeps each artifact's versions and download sources with one publisher.</summary>
public sealed class CompositeCatalog
{
    private readonly Dictionary<string, CatalogSnapshot> publishers;

    internal CompositeCatalog(Dictionary<string, CatalogSnapshot> publishers, IReadOnlyList<string> unavailable)
    {
        this.publishers = publishers;
        UnavailableSources = unavailable;
        Artifacts = Array.AsReadOnly(publishers.SelectMany(pair => pair.Value.Catalog.GetVersions(pair.Key)
            .Select(version => pair.Value.Catalog.GetArtifact(pair.Key, version))).ToArray());
    }

    public IReadOnlyList<ArtifactEntry> Artifacts { get; }

    /// <summary>Gets the IDs of optional feeds that failed to load or verify.</summary>
    /// <value>Normalized publisher IDs in feed order.</value>
    public IReadOnlyList<string> UnavailableSources { get; }

    /// <summary>Gets the selected publisher's original snapshot, including its provenance.</summary>
    public CatalogSnapshot GetPublisher(string id) => publishers[id];

    public ArtifactInstallRequest Artifact(string id, string? version = null, ArtifactHostContext? hostContext = null)
        => GetPublisher(id).Catalog.Artifact(id, version, hostContext);
}
