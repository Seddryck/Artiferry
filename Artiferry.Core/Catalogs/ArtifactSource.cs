namespace Artiferry.Core;

public sealed class ArtifactSource
{
    internal ArtifactSource(string name, ArtifactSourceKind kind, string artifact, string version,
        string archiveDigest, string location, string? manifestDigest)
    {
        Name = name;
        Kind = kind;
        Artifact = artifact;
        Version = version;
        ArchiveDigest = archiveDigest;
        Location = location;
        ManifestDigest = manifestDigest;
    }

    public string Name { get; }

    public ArtifactSourceKind Kind { get; }

    public string Artifact { get; }

    public string Version { get; }

    public string ArchiveDigest { get; }

    public string DisplayName => Location;

    public string? ManifestDigest { get; }

    internal string Location { get; }
}
