using System.Text.Json.Nodes;

namespace Artiferry.Core.Testing;

internal static class OfflineTestCatalog
{
    internal static Task<Catalog> CreateAsync(string directory, params (string Version, byte[] Zip)[] versions)
        => CreateAsync(directory, versions.Select(item => new Entry(item.Version, item.Zip)));

    internal static async Task<Catalog> CreateAsync(string directory, IEnumerable<Entry> versions, Action<JsonObject>? configure = null)
    {
        var archives = Directory.CreateDirectory(Path.Combine(directory, "archives")).FullName;
        var document = JsonNode.Parse("""
            {
              "schemaVersion": "1.0",
              "defaultSource": "offline",
              "sources": {
                "offline": { "type": "file-zip", "base": "./archives", "template": "{id}-{version}.zip" }
              },
              "artifacts": []
            }
            """)!.AsObject();
        var artifacts = document["artifacts"]!.AsArray();
        foreach (var (version, zip, requirements) in versions)
        {
            await File.WriteAllBytesAsync(Path.Combine(archives, $"sales-schema-{version}.zip"), zip);
            var entry = new JsonObject
            {
                ["artifact"] = "sales-schema",
                ["version"] = version,
                ["digests"] = new JsonObject { ["archive"] = ArtifactTestData.Digest(zip) },
            };
            if (requirements is not null)
                entry["requires"] = requirements.DeepClone();

            artifacts.Add(entry);
        }

        configure?.Invoke(document);
        var path = Path.Combine(directory, "catalog.json");
        await File.WriteAllTextAsync(path, document.ToJsonString());
        return await Catalog.OpenAsync(CatalogSource.FromFile(path));
    }

    internal sealed record Entry(string Version, byte[] Zip, JsonNode? Requirements = null);
}
