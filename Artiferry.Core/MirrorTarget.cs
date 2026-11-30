namespace Artiferry.Core;

public sealed class MirrorTarget
{
    private MirrorTarget(string directory, Uri? httpsBase)
    {
        Directory = DirectoryPaths.Normalize(directory);
        if (Path.GetDirectoryName(Directory) is null)
            throw new ArgumentException("The mirror directory must have a parent directory.", nameof(directory));

        HttpsBase = httpsBase;
    }

    public string Directory { get; }

    public Uri? HttpsBase { get; }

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
