using System.Security.Cryptography;
using System.Text.Json;

namespace Artiferry.Core;

public sealed class CatalogReader
{
    private static readonly HttpClient SharedClient = new();
    private readonly HttpClient httpClient;

    public CatalogReader()
        : this(SharedClient)
    {
    }

    public CatalogReader(HttpClient httpClient)
        => this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));

    public async Task<CatalogInspection> InspectAsync(
        CatalogSource source, CancellationToken cancellationToken = default)
        => (await LoadAsync(source, cancellationToken).ConfigureAwait(false)).Inspection;

    public async Task<Catalog> ReadAsync(CatalogSource source, CancellationToken cancellationToken = default)
    {
        var result = await LoadAsync(source, cancellationToken).ConfigureAwait(false);
        return result.Document is { } document ? new Catalog(document) : throw new CatalogReadException(result.Inspection);
    }

    private async Task<(CatalogInspection Inspection, CatalogDocument? Document)> LoadAsync(
        CatalogSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var integrity = source.ExpectedSha256 is null ? CatalogIntegrity.NotConfigured : CatalogIntegrity.NotChecked;
        byte[] bytes;
        try
        {
            bytes = await ReadBytesAsync(source, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && source.Kind == CatalogSourceKind.Https)
        {
            return Unavailable(CatalogDiagnosticCode.RequestTimeout);
        }
        catch (HttpRequestException)
        {
            return Unavailable(CatalogDiagnosticCode.HttpFailure);
        }
        catch (FileNotFoundException) when (source.Kind == CatalogSourceKind.EmbeddedResource)
        {
            return Unavailable(CatalogDiagnosticCode.ResourceNotFound);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return Unavailable(CatalogDiagnosticCode.FileNotFound);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Unavailable(CatalogDiagnosticCode.ReadFailed);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (source.ExpectedSha256 is { } expected)
        {
            if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                return (new(source, CatalogInspectionStatus.IntegrityCheckFailed, CatalogIntegrity.Mismatch,
                    CatalogDiagnosticCode.DigestMismatch), null);
            }

            integrity = CatalogIntegrity.Verified;
        }

        try
        {
            var document = CatalogDocument.Parse(bytes, Path.GetDirectoryName(source.Path));
            return (new(source, CatalogInspectionStatus.Valid, integrity,
                FormatVersion: CatalogDocument.SchemaVersion, ArtifactCount: document.Artifacts.Count), document);
        }
        catch (JsonException)
        {
            return Invalid(CatalogDiagnosticCode.MalformedJson);
        }
        catch (NotSupportedException)
        {
            return Invalid(CatalogDiagnosticCode.UnsupportedFormatVersion);
        }
        catch (InvalidDataException)
        {
            return Invalid(CatalogDiagnosticCode.InvalidDocument);
        }

        (CatalogInspection, CatalogDocument?) Unavailable(CatalogDiagnosticCode diagnostic)
            => (new(source, CatalogInspectionStatus.Unavailable, integrity, diagnostic), null);

        (CatalogInspection, CatalogDocument?) Invalid(CatalogDiagnosticCode diagnostic)
            => (new(source, CatalogInspectionStatus.InvalidCatalog, integrity, diagnostic), null);
    }

    private async Task<byte[]> ReadBytesAsync(CatalogSource source, CancellationToken cancellationToken)
    {
        if (source.Kind == CatalogSourceKind.File)
            return await File.ReadAllBytesAsync(source.Path!, cancellationToken).ConfigureAwait(false);
        if (source.Kind == CatalogSourceKind.Https)
            return await httpClient.GetByteArrayAsync(source.Uri!, cancellationToken).ConfigureAwait(false);

        using var resource = source.Assembly!.GetManifestResourceStream(source.ResourceName!)
            ?? throw new FileNotFoundException("The catalog resource is missing.");
        using var bytes = new MemoryStream();
        await resource.CopyToAsync(bytes, cancellationToken).ConfigureAwait(false);
        return bytes.ToArray();
    }
}
