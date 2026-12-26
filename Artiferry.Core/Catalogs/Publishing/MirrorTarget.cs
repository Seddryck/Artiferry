namespace Artiferry.Core;

public sealed class MirrorTarget
{
    internal const string DefaultCatalogFileName = "catalog.json";
    internal const string ArchiveDirectory = "archives";

    internal MirrorTarget(string directory, Uri? httpsBase, string catalogFileName = DefaultCatalogFileName)
    {
        Directory = DirectoryPaths.Normalize(directory);
        if (Path.GetDirectoryName(Directory) is null)
            throw new ArgumentException("The mirror directory must have a parent directory.", nameof(directory));

        if (string.IsNullOrWhiteSpace(catalogFileName) || catalogFileName.EndsWith('.') || catalogFileName.EndsWith(' ')
            || catalogFileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || catalogFileName.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0
            || string.Equals(catalogFileName, ArchiveDirectory, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The catalog filename must be a valid filename distinct from the archives directory.", nameof(catalogFileName));

        CatalogFileName = catalogFileName;
        HttpsBase = httpsBase;
    }

    public string Directory { get; }

    public Uri? HttpsBase { get; }

    internal string CatalogFileName { get; }

    public static MirrorTarget Offline(string directory) => new(directory, null);

    public static MirrorTarget Https(string directory, Uri hostingBase)
    {
        ArgumentNullException.ThrowIfNull(hostingBase);
        if (!hostingBase.IsAbsoluteUri || hostingBase.Scheme != Uri.UriSchemeHttps
            || hostingBase.UserInfo.Length != 0 || hostingBase.Query.Length != 0 || hostingBase.Fragment.Length != 0)
            throw new ArgumentException("An absolute HTTPS hosting base is required.", nameof(hostingBase));

        return new(directory, new Uri(hostingBase.AbsoluteUri.TrimEnd('/') + "/"));
    }
}
