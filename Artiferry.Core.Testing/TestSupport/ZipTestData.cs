using System.IO.Compression;

namespace Artiferry.Core.Testing;

internal static class ZipTestData
{
    internal static byte[] Create(params (string Path, string Content)[] files)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                using var writer = new StreamWriter(archive.CreateEntry(path).Open());
                writer.Write(content);
            }
        }

        return output.ToArray();
    }

    internal static async Task<ArtifactFetcher> CreateFetcherAsync(string archiveName, byte[] content, string version = "1.0")
    {
        await File.WriteAllBytesAsync(archiveName, content);
        return new(new ArtifactSource("offline", ArtifactSourceKind.FileZip, "sales-schema", version,
            ArtifactFetcherTest.Digest(content), archiveName, null));
    }
}
