using System.Text.Json;
using System.Text.Json.Serialization;

namespace Artiferry.Core;

public sealed class ArtifactMirror
{
    private const string ArchiveDirectory = "archives";
    private const string CatalogFileName = "catalog.json";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly Catalog catalog;
    private readonly Func<ArtifactSource, ArtifactFetcher> createFetcher;

    public ArtifactMirror(Catalog catalog, Func<ArtifactSource, ArtifactFetcher> createFetcher)
    {
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        this.createFetcher = createFetcher ?? throw new ArgumentNullException(nameof(createFetcher));
    }

    public async Task<MirrorResult> CreateAsync(
        MirrorTarget target, IReadOnlyList<MirrorSelection> selections, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(selections);
        cancellationToken.ThrowIfCancellationRequested();
        if (selections.Count == 0)
            throw new ArgumentException("Specify at least one artifact version to mirror.", nameof(selections));
        if (Directory.Exists(target.Directory) || File.Exists(target.Directory))
            throw new IOException("The mirror destination already exists.");

        var entries = selections.Select(selection =>
        {
            ArgumentNullException.ThrowIfNull(selection);
            var entry = catalog.GetArtifact(selection.Artifact, selection.Version);
            return (Entry: entry, Source: entry.GetSource());
        }).ToArray();

        var document = WriteCatalog(target, entries.Select(selection => selection.Entry));
        _ = CatalogDocument.Parse(document, target.Directory);

        using var stage = new StagedDirectory(target.Directory);
        foreach (var (entry, source) in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fetcher = createFetcher(source);
            if (!ReferenceEquals(fetcher.Source, source))
                throw new InvalidOperationException("The fetcher must use the source selected for the mirror.");

            var archive = Path.Combine(stage.StagingPath, ArchiveDirectory, entry.Artifact, entry.Version + ".zip");
            Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
            await using var zip = await fetcher.FetchAsync(cancellationToken).ConfigureAwait(false);
            await using var file = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await zip.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
        }

        await File.WriteAllBytesAsync(Path.Combine(stage.StagingPath, CatalogFileName), document, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        stage.Promote(replaceExisting: false);
        return new(Path.Combine(target.Directory, CatalogFileName));
    }

    private static byte[] WriteCatalog(MirrorTarget target, IEnumerable<ArtifactEntry> entries)
    {
        var https = target.HttpsBase;
        var document = new
        {
            schemaVersion = CatalogDocument.SchemaVersion,
            defaultSource = "mirror",
            sources = new
            {
                mirror = new
                {
                    type = https is null ? "file-zip" : "https-zip",
                    @base = https is null ? "./" + ArchiveDirectory : new Uri(https, ArchiveDirectory + "/").AbsoluteUri,
                    template = "{id}/{version}.zip",
                },
            },
            artifacts = entries.Select(entry => new
            {
                artifact = entry.Artifact,
                version = entry.Version,
                digests = new { archive = entry.ArchiveDigest },
                metadata = entry.Metadata,
                requires = entry.Requirements.Count == 0 ? null : entry.Requirements.Select(requirement => requirement.Definition),
            }),
        };

        return JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions);
    }
}
