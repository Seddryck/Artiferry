using System.Reflection;

namespace Artiferry.Core;

public sealed class CatalogSource
{
    private CatalogSource(CatalogSourceKind kind, string displayName, string? expectedSha256)
    {
        Kind = kind;
        DisplayName = displayName;
        ExpectedSha256 = expectedSha256;
    }

    public CatalogSourceKind Kind { get; }

    public string DisplayName { get; }

    public string? ExpectedSha256 { get; }

    internal string? BaseDirectory { get; private init; }

    internal ReadOnlyMemory<byte> Content { get; private init; }

    internal string? Path { get; private init; }

    // Windows can strip trailing dots and spaces during GetFullPath, before mirror validation.
    internal string? OriginalFileName { get; private init; }

    internal Uri? Uri { get; private init; }

    internal Assembly? Assembly { get; private init; }

    internal string? ResourceName { get; private init; }

    /// <summary>Captures a private copy of catalog or detached signature bytes.</summary>
    public static CatalogSource FromBytes(ReadOnlyMemory<byte> bytes, string? expectedSha256 = null, string? baseDirectory = null)
        => new(CatalogSourceKind.Bytes, "catalog bytes", ValidateDigest(expectedSha256))
        {
            Content = bytes.ToArray(),
            BaseDirectory = baseDirectory is null ? null : System.IO.Path.GetFullPath(baseDirectory),
        };

    public static CatalogSource FromFile(string path, string? expectedSha256 = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = System.IO.Path.GetFullPath(path);
        return new(CatalogSourceKind.File, fullPath, ValidateDigest(expectedSha256))
        {
            Path = fullPath,
            OriginalFileName = System.IO.Path.GetFileName(path),
        };
    }

    public static CatalogSource FromHttps(Uri uri, string? expectedSha256 = null)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("An absolute HTTPS URI is required.", nameof(uri));

        var safeUri = new UriBuilder(uri) { UserName = string.Empty, Password = string.Empty, Query = string.Empty, Fragment = string.Empty };
        return new(CatalogSourceKind.Https, safeUri.Uri.AbsoluteUri, ValidateDigest(expectedSha256)) { Uri = uri };
    }

    public static CatalogSource FromEmbeddedResource(Assembly assembly, string resourceName, string? expectedSha256 = null)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);
        return new(CatalogSourceKind.EmbeddedResource, $"{assembly.GetName().Name}:{resourceName}", ValidateDigest(expectedSha256))
        {
            Assembly = assembly,
            ResourceName = resourceName,
        };
    }

    internal static CatalogSource FromContent(CatalogSourceKind kind, string? expectedSha256, string? baseDirectory)
        => new(kind, kind == CatalogSourceKind.Stream ? "catalog stream" : "catalog bytes", ValidateDigest(expectedSha256))
        {
            BaseDirectory = baseDirectory is null ? null : System.IO.Path.GetFullPath(baseDirectory),
        };

    internal static string? ValidateDigest(string? expectedSha256)
    {
        if (expectedSha256 is not null && (expectedSha256.Length != 64 || !expectedSha256.All(Uri.IsHexDigit)))
            throw new ArgumentException("The expected SHA-256 must contain 64 hexadecimal characters.", nameof(expectedSha256));
        return expectedSha256?.ToLowerInvariant();
    }
}
