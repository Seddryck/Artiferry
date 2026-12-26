using System.Text.Json;

namespace Artiferry.Core;

public sealed class ArtifactEntry
{
    internal ArtifactEntry(string artifact, string version, string archiveDigest, JsonElement? metadata,
        List<ArtifactSource> sources, string? defaultSource, IReadOnlyList<ArtifactRequirement> requirements)
    {
        Artifact = artifact;
        Version = version;
        ArchiveDigest = archiveDigest;
        Metadata = metadata;
        Requirements = requirements;
        Sources = sources.AsReadOnly();
        DefaultSource = defaultSource;
    }

    public string Artifact { get; }

    public string Version { get; }

    public string ArchiveDigest { get; }

    public JsonElement? Metadata { get; }

    public IReadOnlyList<ArtifactRequirement> Requirements { get; }

    public IReadOnlyList<ArtifactSource> Sources { get; }

    internal string? DefaultSource { get; }

    public ArtifactSource GetSource(string? name = null)
    {
        var selected = name ?? DefaultSource;
        if (selected is not null)
        {
            return Sources.FirstOrDefault(source => source.Name == selected)
                ?? throw new KeyNotFoundException("The selected source is unavailable for this artifact.");
        }

        return Sources.Count == 1 ? Sources[0] : throw new InvalidOperationException("Select an artifact source explicitly.");
    }
}
