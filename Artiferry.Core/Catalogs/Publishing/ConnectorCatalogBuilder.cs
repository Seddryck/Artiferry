using System.Security.Cryptography;
using System.Text.Json;

namespace Artiferry.Core;

/// <summary>Builds a signed, relocatable catalog snapshot from DubUrl connector ZIPs.</summary>
public sealed class ConnectorCatalogBuilder
{
    private const string CatalogFileName = "catalog.json";
    private const string SignatureFileName = CatalogFileName + ".sig";
    private const string ArchiveDirectory = "archives";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public async Task<ConnectorCatalogBuildResult> BuildAsync(string inputDirectory, string outputDirectory,
        RSA signingKey, string keyId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(signingKey);
        cancellationToken.ThrowIfCancellationRequested();
        var input = DirectoryPaths.Normalize(inputDirectory);
        var output = DirectoryPaths.Normalize(outputDirectory);
        if (Path.Exists(output))
            throw new IOException("The catalog output path already exists.");

        var archives = new List<string>();
        foreach (var path in Directory.EnumerateFiles(input))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                archives.Add(path);
        }

        if (archives.Count == 0)
            throw new InvalidDataException("The input directory contains no top-level connector ZIPs.");

        using var stage = new StagedDirectory(output);
        var artifacts = new List<SnapshotArtifact>(archives.Count);
        var locations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var archive in archives.Order(StringComparer.Ordinal))
        {
            var snapshot = Path.Combine(stage.StagingPath, Path.GetRandomFileName());
            var artifact = await PrepareArchiveAsync(archive, snapshot, cancellationToken).ConfigureAwait(false);
            var (id, version, _, _) = artifact.Manifest;
            var relativePath = Path.Combine(id, version + ".zip");
            if (!locations.TryAdd(relativePath, archive))
            {
                throw new InvalidDataException(
                    $"Connector '{id}' version '{version}' from '{archive}' conflicts with '{locations[relativePath]}'.");
            }

            var destination = Path.Combine(stage.StagingPath, ArchiveDirectory, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Move(snapshot, destination);
            artifacts.Add(artifact);
        }

        var catalog = WriteCatalog(artifacts);
        _ = CatalogDocument.Parse(catalog, output);
        cancellationToken.ThrowIfCancellationRequested();
        var signature = CatalogSignature.Sign(catalog, keyId, signingKey);
        await File.WriteAllBytesAsync(Path.Combine(stage.StagingPath, CatalogFileName), catalog, cancellationToken).ConfigureAwait(false);
        await File.WriteAllBytesAsync(Path.Combine(stage.StagingPath, SignatureFileName), signature, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        stage.Promote(replaceExisting: false);

        return new(Path.Combine(output, CatalogFileName), Path.Combine(output, SignatureFileName), artifacts.Count);
    }

    private static async Task<SnapshotArtifact> PrepareArchiveAsync(string input, string snapshot, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if ((File.GetAttributes(input) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Connector ZIP '{input}' is a link or reparse point.");

        await using (var original = File.OpenRead(input))
        await using (var copy = new FileStream(snapshot, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            await original.CopyToAsync(copy, token).ConfigureAwait(false);

        await using var staged = new FileStream(snapshot, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var digest = await SHA256.HashDataAsync(staged, token).ConfigureAwait(false);
        staged.Position = 0;
        try
        {
            var manifest = await ConnectorPackManifest.ReadAsync(staged, token).ConfigureAwait(false);
            return new(manifest, "sha256:" + Convert.ToHexString(digest).ToLowerInvariant());
        }
        catch (ArtifactArchiveException exception)
        {
            throw new ArtifactArchiveException(exception.Code, $"Connector ZIP '{input}': {exception.Message}", exception.FileName, exception);
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException($"Connector ZIP '{input}': {exception.Message}", exception);
        }
    }

    private static byte[] WriteCatalog(List<SnapshotArtifact> artifacts)
        => JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = CatalogDocument.SchemaVersion,
            defaultSource = "archives",
            sources = new
            {
                archives = new { type = "file-zip", @base = "./" + ArchiveDirectory, template = "{id}/{version}.zip" },
            },
            artifacts = artifacts.OrderBy(item => item.Manifest.Provider, StringComparer.Ordinal)
                .ThenBy(item => item.Manifest.Version, StringComparer.Ordinal).Select(item => new
                {
                    artifact = item.Manifest.Provider,
                    version = item.Manifest.Version,
                    digests = new { archive = item.ArchiveDigest },
                    metadata = item.Manifest.Metadata,
                    requires = item.Manifest.Requirements,
                }),
        }, JsonOptions);

    private sealed record SnapshotArtifact(ConnectorPackManifest Manifest, string ArchiveDigest);
}
