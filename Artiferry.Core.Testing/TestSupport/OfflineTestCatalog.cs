using System.Text.Json;

namespace Artiferry.Core.Testing;

internal static class OfflineTestCatalog
{
    internal static async Task<Catalog> CreateAsync(string directory, params (string Version, byte[] Zip)[] versions)
    {
        var archives = Directory.CreateDirectory(Path.Combine(directory, "archives")).FullName;
        foreach (var (version, zip) in versions)
            await File.WriteAllBytesAsync(Path.Combine(archives, $"sales-schema-{version}.zip"), zip);

        var path = Path.Combine(directory, "catalog.json");
        var document = new
        {
            schemaVersion = "1.0",
            defaultSource = "offline",
            sources = new { offline = new { type = "file-zip", @base = "./archives", template = "{id}-{version}.zip" } },
            artifacts = versions.Select(version => new
            {
                artifact = "sales-schema",
                version = version.Version,
                digests = new { archive = ArtifactFetcherTest.Digest(version.Zip) },
            }),
        };
        await File.WriteAllBytesAsync(path, JsonSerializer.SerializeToUtf8Bytes(document));
        return await new CatalogReader().ReadAsync(CatalogSource.FromFile(path));
    }
}
