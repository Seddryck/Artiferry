using System.Text.Json;

namespace Artiferry.Core;

public sealed class ArtifactMirror
{
    private readonly Catalog catalog;
    private readonly Func<ArtifactSource, ArtifactFetcher> createFetcher;

    public ArtifactMirror(Catalog catalog, Func<ArtifactSource, ArtifactFetcher> createFetcher)
    {
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        this.createFetcher = createFetcher ?? throw new ArgumentNullException(nameof(createFetcher));
    }

    public Task<MirrorResult> CreateAsync(
        MirrorTarget target, IReadOnlyList<MirrorSelection> selections, CancellationToken cancellationToken = default)
        => CreateAsync(target, selections, options: null, projectMetadata: null, cancellationToken);

    internal async Task<MirrorResult> CreateAsync(
        MirrorTarget target, IReadOnlyList<MirrorSelection> selections, ArtifactSourceOptions.Configuration? options,
        Func<ArtifactEntry, JsonElement?>? projectMetadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(selections);
        cancellationToken.ThrowIfCancellationRequested();
        if (selections.Count == 0)
            throw new ArgumentException("Specify at least one artifact version to mirror.", nameof(selections));
        if (Directory.Exists(target.Directory) || File.Exists(target.Directory))
            throw new IOException("The mirror destination already exists.");

        var configuration = options ?? ArtifactSourceOptions.Configuration.Default;
        var entries = new List<(ArtifactEntry Entry, ArtifactSource Source)>(selections.Count);
        var sourceFailures = new List<Exception>();
        foreach (var selection in selections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(selection);
            var entry = catalog.GetArtifact(selection.Artifact, selection.Version);
            try
            {
                entries.Add((entry, selection.ResolveSource(entry, configuration)));
            }
            catch (Exception exception) when (options is not null && exception is (KeyNotFoundException or InvalidOperationException))
            {
                sourceFailures.Add(new InvalidOperationException(
                    $"Cannot resolve the mirror source for '{entry.Artifact}' version '{entry.Version}'. {exception.Message}", exception));
            }
        }

        if (sourceFailures.Count > 0)
            throw new AggregateException("The mirror source could not be resolved for every selected entry.", sourceFailures);

        var document = CatalogWriter.Write(target.Directory, "mirror", target.HttpsBase,
            entries.Select(selection => ToCatalogEntry(selection.Entry, projectMetadata, cancellationToken)));

        cancellationToken.ThrowIfCancellationRequested();
        using var stage = new StagedDirectory(target.Directory);
        foreach (var (entry, source) in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fetcher = configuration.Bind(source, createFetcher);

            var archive = Path.Combine(stage.StagingPath, CatalogWriter.ArchivePath(entry.Artifact, entry.Version));
            Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
            await using var zip = await fetcher.FetchAsync(cancellationToken).ConfigureAwait(false);
            await using var file = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await zip.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
        }

        await File.WriteAllBytesAsync(Path.Combine(stage.StagingPath, target.CatalogFileName), document, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        stage.Promote(replaceExisting: false);
        return new(Path.Combine(target.Directory, target.CatalogFileName));
    }

    private static CatalogWriter.Entry ToCatalogEntry(ArtifactEntry entry, Func<ArtifactEntry, JsonElement?>? projectMetadata,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var metadata = projectMetadata is null ? entry.Metadata : projectMetadata(entry);
        if (metadata is { ValueKind: not JsonValueKind.Object })
            throw new ArgumentException("The metadata projection must return a JSON object or null.", nameof(projectMetadata));

        return new(entry.Artifact, entry.Version, entry.ArchiveDigest, metadata,
            entry.Requirements.Count == 0 ? null : entry.Requirements.Select(requirement => (object)requirement.Definition));
    }
}
