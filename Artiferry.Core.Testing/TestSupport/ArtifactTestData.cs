using System.Security.Cryptography;

namespace Artiferry.Core.Testing;

internal static class ArtifactTestData
{
    internal static string Digest(byte[] bytes) => "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    internal static byte[] ExampleBytes()
    {
        using var resource = typeof(ArtifactTestData).Assembly.GetManifestResourceStream("catalog-1.0.json")!;
        using var bytes = new MemoryStream();
        resource.CopyTo(bytes);
        return bytes.ToArray();
    }
}
