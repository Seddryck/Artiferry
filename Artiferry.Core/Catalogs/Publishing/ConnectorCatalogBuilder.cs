using System.Security.Cryptography;

namespace Artiferry.Core;

/// <summary>Builds a signed, relocatable catalog snapshot from DubUrl connector ZIPs.</summary>
public sealed class ConnectorCatalogBuilder
{
    private const string SignatureFileName = CatalogWriter.DefaultFileName + ".sig";

    public async Task<ConnectorCatalogBuildResult> BuildAsync(string inputDirectory, string outputDirectory,
        RSA signingKey, string keyId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(signingKey);
        return await BuildCoreAsync(inputDirectory, outputDirectory,
            bytes => Task.FromResult(CatalogSignature.Sign(bytes, keyId, signingKey)), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Publishes a v2 snapshot using a durable revision reservation.</summary>
    public async Task<ConnectorCatalogBuildResult> BuildSignedAsync(string inputDirectory, string outputDirectory,
        CatalogPublisher publisher, DateTimeOffset? expiresAt = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(publisher);
        CatalogPublication? publication = null;
        var result = await BuildCoreAsync(inputDirectory, outputDirectory, SignAsync, cancellationToken).ConfigureAwait(false);
        return result with { Publication = publication };

        async Task<byte[]> SignAsync(byte[] bytes)
        {
            publication = await publisher.SignAsync(bytes, expiresAt, cancellationToken).ConfigureAwait(false);
            return publication.Signature;
        }
    }

    private static async Task<ConnectorCatalogBuildResult> BuildCoreAsync(string inputDirectory, string outputDirectory,
        Func<byte[], Task<byte[]>> signAsync, CancellationToken cancellationToken)
    {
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
        var artifacts = new List<CatalogWriter.Entry>(archives.Count);
        var locations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var archive in archives.Order(StringComparer.Ordinal))
        {
            var snapshot = Path.Combine(stage.StagingPath, Path.GetRandomFileName());
            var artifact = await PrepareArchiveAsync(archive, snapshot, cancellationToken).ConfigureAwait(false);
            var (id, version, _, _, _) = artifact;
            var relativePath = CatalogWriter.ArchivePath(id, version);
            if (!locations.TryAdd(relativePath, archive))
            {
                throw new InvalidDataException(
                    $"Connector '{id}' version '{version}' from '{archive}' conflicts with '{locations[relativePath]}'.");
            }

            var destination = Path.Combine(stage.StagingPath, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Move(snapshot, destination);
            artifacts.Add(artifact);
        }

        var catalog = CatalogWriter.Write(output, "archives", null,
            artifacts.OrderBy(item => item.Id, StringComparer.Ordinal).ThenBy(item => item.Version, StringComparer.Ordinal));
        cancellationToken.ThrowIfCancellationRequested();
        var signature = await signAsync(catalog).ConfigureAwait(false);
        await File.WriteAllBytesAsync(Path.Combine(stage.StagingPath, CatalogWriter.DefaultFileName), catalog, cancellationToken).ConfigureAwait(false);
        await File.WriteAllBytesAsync(Path.Combine(stage.StagingPath, SignatureFileName), signature, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        stage.Promote(replaceExisting: false);

        return new(Path.Combine(output, CatalogWriter.DefaultFileName), Path.Combine(output, SignatureFileName), artifacts.Count);
    }

    private static async Task<CatalogWriter.Entry> PrepareArchiveAsync(string input, string snapshot, CancellationToken token)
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
            return new(manifest.Provider, manifest.Version, "sha256:" + Convert.ToHexString(digest).ToLowerInvariant(),
                manifest.Metadata, manifest.Requirements);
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
}
