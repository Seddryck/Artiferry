using System.Text.Json;

namespace Artiferry.Core;

public sealed class ArtifactEntry
{
    internal ArtifactEntry(string artifact, string version, string archiveDigest, JsonElement? metadata,
        List<ArtifactSource> sources, string? defaultSource)
    {
        Artifact = artifact;
        Version = version;
        ArchiveDigest = archiveDigest;
        Metadata = metadata;
        Sources = sources.AsReadOnly();
        DefaultSource = defaultSource;
    }

    public string Artifact { get; }

    public string Version { get; }

    public string ArchiveDigest { get; }

    public JsonElement? Metadata { get; }

    public IReadOnlyList<ArtifactSource> Sources { get; }

    internal string? DefaultSource { get; }
}
