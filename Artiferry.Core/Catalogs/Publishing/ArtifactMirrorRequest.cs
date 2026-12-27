using System.Text.Json;

namespace Artiferry.Core;

public sealed class ArtifactMirrorRequest
{
    private readonly Catalog catalog;
    private readonly IReadOnlyList<MirrorSelection> entries;
    private readonly ArtifactSourceOptions sourceOptions = new();
    private Func<ArtifactSource, ArtifactFetcher> createFetcher = ArtifactFetcher.CreateDefault;
    private Func<ArtifactEntry, JsonElement?>? projectMetadata;
    private CatalogSource? catalogLocation;
    private string? outputDirectory;

    internal ArtifactMirrorRequest(Catalog catalog, IReadOnlyList<MirrorSelection> entries)
    {
        this.catalog = catalog;
        this.entries = entries;
    }

    /// <summary>Uses the named upstream source for entries without an explicit source.</summary>
    public ArtifactMirrorRequest FromSource(string name)
    {
        sourceOptions.SetSource(name);
        return this;
    }

    /// <summary>Creates fetchers for the selected sources, except when an explicit OCI client handles the source.</summary>
    public ArtifactMirrorRequest WithFetcherFactory(Func<ArtifactSource, ArtifactFetcher> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        createFetcher = factory;
        return this;
    }

    /// <summary>Projects each selected entry's metadata before fetching archives. Return a JSON object or null to omit metadata.</summary>
    public ArtifactMirrorRequest WithMetadataProjection(Func<ArtifactEntry, JsonElement?> projection)
    {
        ArgumentNullException.ThrowIfNull(projection);
        projectMetadata = projection;
        return this;
    }

    /// <summary>Uses the configured registry client when fetching from OCI.</summary>
    public ArtifactMirrorRequest WithOciRegistryClient(OciRegistryClient client)
    {
        sourceOptions.SetRegistryClient(client);
        return this;
    }

    /// <summary>Sets the file path or HTTPS URL at which readers will open the generated catalog.</summary>
    public ArtifactMirrorRequest WithCatalogLocation(CatalogSource location)
    {
        ArgumentNullException.ThrowIfNull(location);
        if (location.Kind is not (CatalogSourceKind.File or CatalogSourceKind.Https) || location.ExpectedSha256 is not null)
            throw new ArgumentException("Supply a file or HTTPS catalog location without an expected digest.", nameof(location));

        catalogLocation = location;
        return this;
    }

    /// <summary>Sets the local output directory. With no catalog location, writes an offline catalog.json.</summary>
    public ArtifactMirrorRequest WriteTo(string directory)
    {
        outputDirectory = DirectoryPaths.Normalize(directory);
        return this;
    }

    /// <summary>Creates the complete mirror bundle in a new local directory.</summary>
    public async Task<MirrorResult> CreateAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var target = ResolveTarget();
        var configuration = sourceOptions.Capture();
        var mirror = new ArtifactMirror(catalog, createFetcher);
        return await mirror.CreateAsync(target, entries, configuration, projectMetadata, cancellationToken).ConfigureAwait(false);
    }

    private MirrorTarget ResolveTarget()
    {
        if (catalogLocation is { Path: { } path, OriginalFileName: { } fileName })
        {
            var directory = Path.GetDirectoryName(path)
                ?? throw new ArgumentException("The catalog path must identify a file in the mirror directory.");
            var target = new MirrorTarget(directory, null, fileName);
            if (outputDirectory is not null && !DirectoryPaths.Comparer.Equals(outputDirectory, directory))
                throw new InvalidOperationException("The output directory must match the directory of the file catalog.");

            return target;
        }

        if (catalogLocation?.Uri is { } uri)
        {
            if (uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath.EndsWith('/'))
                throw new ArgumentException("The HTTPS catalog URL must identify a file and omit credentials, query, and fragment.");

            var directory = outputDirectory
                ?? throw new InvalidOperationException("Set the local output directory with WriteTo for an HTTPS catalog.");
            return new(directory, new Uri(uri, "."), Uri.UnescapeDataString(uri.Segments[^1]));
        }

        return MirrorTarget.Offline(outputDirectory
            ?? throw new InvalidOperationException("Set the catalog location or the local output directory."));
    }
}
