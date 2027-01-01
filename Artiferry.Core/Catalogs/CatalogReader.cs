using System.Security.Cryptography;
using System.Text.Json;

namespace Artiferry.Core;

public sealed partial class CatalogReader
{
    private static readonly HttpClient SharedClient = new();
    private readonly HttpClient httpClient;

    public CatalogReader()
        : this(SharedClient)
    {
    }

    public CatalogReader(HttpClient httpClient)
        => this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));

    public async Task<CatalogInspection> InspectAsync(CatalogSource source, CancellationToken cancellationToken = default)
        => (await LoadAsync(source, cancellationToken).ConfigureAwait(false)).Inspection;

    public async Task<CatalogInspection> InspectAsync(Stream stream, string? expectedSha256 = null,
        string? baseDirectory = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var source = CatalogSource.FromContent(CatalogSourceKind.Stream, expectedSha256, baseDirectory);
        return (await LoadAsync(source, cancellationToken, stream: stream).ConfigureAwait(false)).Inspection;
    }

    public async Task<CatalogInspection> InspectAsync(ReadOnlyMemory<byte> bytes, string? expectedSha256 = null,
        string? baseDirectory = null, CancellationToken cancellationToken = default)
    {
        var source = CatalogSource.FromContent(CatalogSourceKind.Bytes, expectedSha256, baseDirectory);
        return (await LoadAsync(source, cancellationToken, bytes: bytes).ConfigureAwait(false)).Inspection;
    }

    public async Task<Catalog> ReadAsync(CatalogSource source, CancellationToken cancellationToken = default)
        => GetCatalog(await LoadAsync(source, cancellationToken).ConfigureAwait(false));

    /// <summary>Reads from the current stream position and leaves the stream open.</summary>
    public async Task<Catalog> ReadAsync(Stream stream, string? expectedSha256 = null,
        string? baseDirectory = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var source = CatalogSource.FromContent(CatalogSourceKind.Stream, expectedSha256, baseDirectory);
        return GetCatalog(await LoadAsync(source, cancellationToken, stream: stream).ConfigureAwait(false));
    }

    public async Task<Catalog> ReadAsync(ReadOnlyMemory<byte> bytes, string? expectedSha256 = null,
        string? baseDirectory = null, CancellationToken cancellationToken = default)
    {
        var source = CatalogSource.FromContent(CatalogSourceKind.Bytes, expectedSha256, baseDirectory);
        return GetCatalog(await LoadAsync(source, cancellationToken, bytes: bytes).ConfigureAwait(false));
    }

    private static Catalog GetCatalog((CatalogInspection Inspection, CatalogDocument? Document) result)
        => result.Document is { } document ? new Catalog(document) : throw new CatalogReadException(result.Inspection);

    private static async Task<ReadOnlyMemory<byte>> ReadStreamAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        return buffer.ToArray();
    }

    private async Task<(CatalogInspection Inspection, CatalogDocument? Document)> LoadAsync(
        CatalogSource source, CancellationToken cancellationToken, Stream? stream = null, ReadOnlyMemory<byte>? bytes = null)
    {
        var (input, failure) = await FetchAsync(source, cancellationToken, stream, bytes).ConfigureAwait(false);
        if (failure is not null)
            return (failure, null);

        var integrity = CatalogIntegrity.NotConfigured;
        if (source.ExpectedSha256 is { } expected)
        {
            if (!Convert.ToHexString(SHA256.HashData(input.Span)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                return (new(source, CatalogInspectionStatus.IntegrityCheckFailed, CatalogIntegrity.Mismatch,
                    CatalogDiagnosticCode.DigestMismatch), null);
            }

            integrity = CatalogIntegrity.Verified;
        }

        return Parse(source, input, integrity);
    }

    private async Task<(ReadOnlyMemory<byte> Input, CatalogInspection? Failure)> FetchAsync(
        CatalogSource source, CancellationToken cancellationToken, Stream? stream = null, ReadOnlyMemory<byte>? bytes = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var integrity = source.ExpectedSha256 is null ? CatalogIntegrity.NotConfigured : CatalogIntegrity.NotChecked;
        ReadOnlyMemory<byte> input;
        try
        {
            input = bytes ?? (stream is null
                ? await ReadBytesAsync(source, cancellationToken).ConfigureAwait(false)
                : await ReadStreamAsync(stream, cancellationToken).ConfigureAwait(false));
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
        catch (Exception exception) when (source.Kind == CatalogSourceKind.File
            && exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return Unavailable(CatalogDiagnosticCode.FileNotFound);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Unavailable(CatalogDiagnosticCode.ReadFailed);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return (input, null);

        (ReadOnlyMemory<byte>, CatalogInspection) Unavailable(CatalogDiagnosticCode diagnostic)
            => (default, new(source, CatalogInspectionStatus.Unavailable, integrity, diagnostic));
    }

    private static (CatalogInspection Inspection, CatalogDocument? Document) Parse(
        CatalogSource source, ReadOnlyMemory<byte> input, CatalogIntegrity integrity)
    {
        try
        {
            var document = CatalogDocument.Parse(input, source.BaseDirectory ?? Path.GetDirectoryName(source.Path));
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

        (CatalogInspection, CatalogDocument?) Invalid(CatalogDiagnosticCode diagnostic)
            => (new(source, CatalogInspectionStatus.InvalidCatalog, integrity, diagnostic), null);
    }

    private async Task<ReadOnlyMemory<byte>> ReadBytesAsync(CatalogSource source, CancellationToken cancellationToken)
    {
        if (source.Kind == CatalogSourceKind.Bytes)
            return source.Content;
        if (source.Kind == CatalogSourceKind.File)
            return await File.ReadAllBytesAsync(source.Path!, cancellationToken).ConfigureAwait(false);
        if (source.Kind == CatalogSourceKind.Https)
            return await httpClient.GetByteArrayAsync(source.Uri!, cancellationToken).ConfigureAwait(false);

        using var resource = source.Assembly!.GetManifestResourceStream(source.ResourceName!)
            ?? throw new FileNotFoundException("The catalog resource is missing.");
        return await ReadStreamAsync(resource, cancellationToken).ConfigureAwait(false);
    }
}
