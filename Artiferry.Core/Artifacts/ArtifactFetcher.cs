using System.Security.Cryptography;
using System.Text.Json;
using OrasProject.Oras.Content.Exceptions;
using OrasProject.Oras.Oci;
using OrasProject.Oras.Registry.Remote;
using OrasProject.Oras.Registry.Remote.Auth;

namespace Artiferry.Core;

public sealed class ArtifactFetcher
{
    private static readonly HttpClient SharedHttpClient = new();
    private static readonly OciRegistryClient SharedOciClient = new();
    private readonly Func<CancellationToken, Task<Stream>> openSource;
    private readonly byte[] expectedDigest;
    private readonly List<OciManifestValidation> ociManifestValidations = [];

    public ArtifactFetcher(ArtifactSource source)
        : this(source, ArtifactSourceKind.FileZip)
    {
        openSource = _ => Task.FromResult<Stream>(File.OpenRead(source.Location));
    }

    public ArtifactFetcher(ArtifactSource source, HttpClient client)
        : this(source, ArtifactSourceKind.HttpsZip)
    {
        ArgumentNullException.ThrowIfNull(client);
        openSource = token => client.GetStreamAsync(source.Location, token);
    }

    public ArtifactFetcher(ArtifactSource source, IClient client)
        : this(source, OciRegistryClient.FromOras(client))
    {
    }

    public ArtifactFetcher(ArtifactSource source, OciRegistryClient client)
        : this(source, ArtifactSourceKind.Oci)
    {
        ArgumentNullException.ThrowIfNull(client);
        var repository = new Repository(source.Location, client.Bind(source.Location));
        openSource = token => OpenOciAsync(repository, source, token);
    }

    private ArtifactFetcher(ArtifactSource source, ArtifactSourceKind kind)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Kind != kind)
            throw new ArgumentException("The client is incompatible with the artifact source.", nameof(source));

        if (source.ArchiveDigest is null || !source.ArchiveDigest.StartsWith("sha256:", StringComparison.Ordinal)
            || source.ArchiveDigest.Length != 71 || !source.ArchiveDigest[7..].All(Uri.IsHexDigit))
            throw new ArgumentException("The source requires an archive SHA-256 digest.", nameof(source));

        Source = source;
        expectedDigest = Convert.FromHexString(source.ArchiveDigest.AsSpan(7));
        openSource = null!;
    }

    public ArtifactSource Source { get; }

    internal static ArtifactFetcher CreateDefault(ArtifactSource source)
        => source.Kind switch
        {
            ArtifactSourceKind.FileZip => new(source),
            ArtifactSourceKind.HttpsZip => new(source, SharedHttpClient),
            ArtifactSourceKind.Oci => new(source, SharedOciClient),
            _ => throw new ArgumentException("The artifact source kind is unsupported.", nameof(source)),
        };

    /// <summary>Adds a custom validation to run on the verified OCI manifest before requesting its archive blob.</summary>
    public ArtifactFetcher AddOciManifestValidation(OciManifestValidation validation)
    {
        ArgumentNullException.ThrowIfNull(validation);
        if (Source.Kind != ArtifactSourceKind.Oci)
            throw new InvalidOperationException("OCI manifest validation requires an OCI source.");

        lock (ociManifestValidations)
            ociManifestValidations.Add(validation);
        return this;
    }

    /// <summary>Adds a predicate with an explicit violation code and message to report when it returns false.</summary>
    public ArtifactFetcher AddOciManifestValidation(Func<JsonElement, bool> predicate, string code, string message)
        => AddOciManifestValidation(CreateManifestValidation(predicate, code, message));

    internal static OciManifestValidation CreateManifestValidation(Func<JsonElement, bool> predicate, string code, string message)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        return (manifest, _) => ValueTask.FromResult<IReadOnlyList<ArtifactViolation>>(
            predicate(manifest) ? [] : [new ArtifactViolation(code, message)]);
    }

    public async Task<Stream> FetchAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FileStream? staged = null;
        try
        {
            await using (var input = await openSource(cancellationToken).ConfigureAwait(false))
            {
                staged = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), FileMode.CreateNew,
                    FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
                await input.CopyToAsync(staged, cancellationToken).ConfigureAwait(false);
            }

            staged.Position = 0;
            var actualDigest = await SHA256.HashDataAsync(staged, cancellationToken).ConfigureAwait(false);
            if (!actualDigest.AsSpan().SequenceEqual(expectedDigest))
                throw new ArtifactArchiveException(ArtifactArchiveError.DigestMismatch, "The archive SHA-256 digest does not match the catalog.");

            cancellationToken.ThrowIfCancellationRequested();
            staged.Position = 0;
            var result = new VerifiedArchiveStream(staged);
            staged = null;
            return result;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested && Source.Kind != ArtifactSourceKind.FileZip)
        {
            throw new HttpRequestException("The artifact download timed out.", exception);
        }
        catch (MismatchedDigestException exception)
        {
            throw new ArtifactArchiveException(ArtifactArchiveError.DigestMismatch,
                "The archive SHA-256 digest does not match the catalog.", inner: exception);
        }
        catch (HttpIOException exception)
        {
            throw new HttpRequestException("The artifact download was interrupted.", exception);
        }
        catch (OrasProject.Oras.Exceptions.NotFoundException exception)
        {
            throw new HttpRequestException("The OCI registry resource was not found.", exception, System.Net.HttpStatusCode.NotFound);
        }
        finally
        {
            if (staged is not null)
                await staged.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<Stream> OpenOciAsync(Repository repository, ArtifactSource source, CancellationToken token)
    {
        OciManifestValidation[] callbacks;
        lock (ociManifestValidations)
            callbacks = ociManifestValidations.ToArray();

        var manifestDigest = source.ManifestDigest
            ?? throw new InvalidDataException("The OCI source is missing its manifest digest.");

        Descriptor layer;
        try
        {
            var (_, manifest) = await repository.FetchAsync(manifestDigest, token).ConfigureAwait(false);
            await using var manifestStream = manifest;
            using var content = new MemoryStream();
            await manifestStream.CopyToAsync(content, token).ConfigureAwait(false);
            var bytes = content.ToArray();
            if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(manifestDigest[7..], StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The OCI manifest does not match its pinned digest.");

            using var json = JsonDocument.Parse(bytes);
            layer = FindLayer(json.RootElement, source.ArchiveDigest);
            await ValidateOciManifestAsync(json.RootElement, callbacks, token).ConfigureAwait(false);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The OCI manifest is malformed.", exception);
        }
        catch (MismatchedDigestException exception)
        {
            throw new InvalidDataException("The OCI manifest does not match its pinned digest.", exception);
        }

        return await repository.Blobs.FetchAsync(layer, token).ConfigureAwait(false);
    }

    private static async Task ValidateOciManifestAsync(
        JsonElement manifest, OciManifestValidation[] callbacks, CancellationToken token)
    {
        if (callbacks.Length == 0)
            return;

        var violations = new List<ArtifactViolation>();
        for (var index = 0; index < callbacks.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var findings = await callbacks[index](manifest, token).ConfigureAwait(false);
                violations.AddRange(findings);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !token.IsCancellationRequested)
            {
                violations.Add(new("validation-error", $"OCI manifest validation {index + 1} failed: {exception.Message}"));
            }
        }

        token.ThrowIfCancellationRequested();
        if (violations.Count > 0)
            throw new ArtifactValidationException(violations);
    }

    private static Descriptor FindLayer(JsonElement manifest, string archiveDigest)
    {
        if (manifest.ValueKind != JsonValueKind.Object
            || !manifest.TryGetProperty("schemaVersion", out var schema)
            || schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var version) || version != 2
            || !manifest.TryGetProperty("layers", out var layers) || layers.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("An OCI image manifest with layers is required.");

        if (layers.GetArrayLength() != 1)
            throw new InvalidDataException("An OCI ZIP manifest must contain exactly one layer.");

        var layer = layers[0];
        if (layer.ValueKind != JsonValueKind.Object
            || !layer.TryGetProperty("mediaType", out var mediaType) || mediaType.ValueKind != JsonValueKind.String
            || mediaType.GetString() != "application/zip"
            || !layer.TryGetProperty("digest", out var digest) || digest.ValueKind != JsonValueKind.String
            || !string.Equals(archiveDigest, digest.GetString(), StringComparison.OrdinalIgnoreCase)
            || !layer.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number
            || !size.TryGetInt64(out var length) || length < 0)
            throw new InvalidDataException("The OCI layer must describe the approved application/zip archive.");

        return new Descriptor { Digest = archiveDigest, MediaType = "application/zip", Size = length };
    }
}
