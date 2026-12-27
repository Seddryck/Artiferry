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

    public string DisplayName => Kind == ArtifactSourceKind.HttpsZip
        ? new Uri(Location).GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped)
        : Location;

    public string? ManifestDigest { get; }

    internal string Location { get; }

    /// <summary>Creates a resolved HTTPS ZIP source for a specific artifact, version and archive digest.</summary>
    public static ArtifactSource HttpsZip(string artifact, string version, string archiveDigest, Uri archiveUri)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(artifact);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentNullException.ThrowIfNull(archiveUri);
        if (!archiveUri.IsAbsoluteUri || archiveUri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("An absolute HTTPS archive URL is required.", nameof(archiveUri));
        if (!CatalogDocument.IsSha256Digest(archiveDigest))
            throw new ArgumentException("The source requires an archive SHA-256 digest.", nameof(archiveDigest));

        return new("https-zip", ArtifactSourceKind.HttpsZip, artifact, version, archiveDigest.ToLowerInvariant(), archiveUri.AbsoluteUri, null);
    }
}
