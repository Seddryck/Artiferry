using System.Text.Json;
using System.Text.Json.Serialization;

namespace Artiferry.Core;

internal static class CatalogWriter
{
    internal const string DefaultFileName = "catalog.json";
    internal const string ArchiveDirectory = "archives";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    internal static string ArchivePath(string id, string version)
        => Path.Combine(ArchiveDirectory, id, version + ".zip");

    internal static byte[] Write(string directory, string sourceName, Uri? httpsBase, IEnumerable<Entry> entries)
    {
        var source = new
        {
            type = httpsBase is null ? "file-zip" : "https-zip",
            @base = httpsBase is null ? "./" + ArchiveDirectory : new Uri(httpsBase, ArchiveDirectory + "/").AbsoluteUri,
            template = "{id}/{version}.zip",
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = CatalogDocument.SchemaVersion,
            defaultSource = sourceName,
            sources = new Dictionary<string, object> { [sourceName] = source },
            artifacts = entries.Select(entry => new
            {
                artifact = entry.Id,
                version = entry.Version,
                digests = new { archive = entry.ArchiveDigest },
                metadata = entry.Metadata,
                requires = entry.Requirements,
            }),
        }, JsonOptions);

        _ = CatalogDocument.Parse(bytes, directory);
        return bytes;
    }

    internal sealed record Entry(string Id, string Version, string ArchiveDigest, object? Metadata, IEnumerable<object>? Requirements);
}
