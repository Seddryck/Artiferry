using System.Diagnostics.CodeAnalysis;

namespace Artiferry.Core;

public sealed class Catalog
{
    private readonly Dictionary<string, IReadOnlyList<string>> versions;
    private readonly Dictionary<(string Id, string Version), ArtifactEntry> artifacts;

    internal Catalog(CatalogDocument document)
    {
        Artifacts = document.Artifacts;
        artifacts = Artifacts.ToDictionary(entry => (entry.Artifact, entry.Version));
        versions = Artifacts.GroupBy(entry => entry.Artifact, StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => (IReadOnlyList<string>)Array.AsReadOnly(group.Select(entry => entry.Version).ToArray()),
                StringComparer.Ordinal);
    }

    public string FormatVersion => CatalogDocument.SchemaVersion;

    public IReadOnlyList<ArtifactEntry> Artifacts { get; }

    public bool TryGetVersions(string id, [NotNullWhen(true)] out IReadOnlyList<string>? versions)
    {
        ArgumentNullException.ThrowIfNull(id);
        return this.versions.TryGetValue(id, out versions);
    }

    public IReadOnlyList<string> GetVersions(string id)
        => TryGetVersions(id, out var result) ? result : throw new KeyNotFoundException($"Artifact '{id}' was not found.");

    public bool TryGetArtifact(string id, string version, [NotNullWhen(true)] out ArtifactEntry? artifact)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(version);
        return artifacts.TryGetValue((id, version), out artifact);
    }

    public ArtifactEntry GetArtifact(string id, string version)
        => TryGetArtifact(id, version, out var artifact)
            ? artifact : throw new KeyNotFoundException($"Artifact '{id}' version '{version}' was not found.");
}
