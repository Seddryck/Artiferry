using System.Net;
using System.Text.Json.Nodes;

namespace Artiferry.Core.Testing;

public class CatalogDiscoveryTest
{
    [Test]
    public async Task Read_Https_ReturnsVersionLookupsFromOneRead()
    {
        var json = JsonNode.Parse(CatalogDocumentTest.ExampleBytes())!;
        var artifacts = json["artifacts"]!.AsArray();
        var newer = artifacts[0]!.DeepClone();
        newer["version"] = "1.1";
        artifacts.Add(newer);
        var requests = 0;
        using var client = new HttpClient(new StubHttpHandler((_, _) =>
        {
            requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json.ToJsonString()) });
        }));

        var catalog = await new CatalogReader(client).ReadAsync(CatalogSource.FromHttps(new Uri("https://example.com/catalog")));
        Assert.That(catalog.FormatVersion, Is.EqualTo("1.0"));
        Assert.That(catalog.Artifacts, Has.Count.EqualTo(2));
        Assert.That(catalog.TryGetVersions("sales-schema", out var versions), Is.True);
        Assert.That(versions, Is.EqualTo(new[] { "1.0", "1.1" }));
        Assert.That(catalog.GetVersions("sales-schema"), Is.EqualTo(versions));
        Assert.That(catalog.TryGetVersions("unknown", out _), Is.False);
        Assert.Throws<KeyNotFoundException>(() => catalog.GetVersions("unknown"));
        Assert.That(catalog.TryGetArtifact("sales-schema", "1.1", out var entry), Is.True);
        Assert.That(entry, Is.SameAs(catalog.GetArtifact("sales-schema", "1.1")));
        Assert.That(entry!.GetSource().Kind, Is.EqualTo(ArtifactSourceKind.HttpsZip));
        Assert.That(entry.GetSource("oci").Kind, Is.EqualTo(ArtifactSourceKind.Oci));
        Assert.That(catalog.TryGetArtifact("sales-schema", "1.2", out _), Is.False);
        Assert.Throws<KeyNotFoundException>(() => catalog.GetArtifact("sales-schema", "1.2"));
        Assert.That(requests, Is.EqualTo(1));
    }

    [Test]
    public async Task Open_File_ResolvesRelativeZipFromCatalogDirectory()
    {
        using var root = new TestDirectory();
        var bundle = Directory.CreateDirectory(Path.Combine(root.Path, "bundle")).FullName;
        var relocated = Path.Combine(root.Path, "relocated");
        var json = JsonNode.Parse(CatalogDocumentTest.ExampleBytes())!;
        json["sources"] = JsonNode.Parse("""{"offline":{"type":"file-zip","base":"./archives","template":"{id}-{version}.zip"}}""");
        json["defaultSource"] = "offline";
        await File.WriteAllTextAsync(Path.Combine(bundle, "catalog.json"), json.ToJsonString());
        Directory.Move(bundle, relocated);

        var catalog = await Catalog.OpenAsync(CatalogSource.FromFile(Path.Combine(relocated, "catalog.json")));
        var source = catalog.GetArtifact("sales-schema", "1.0").GetSource();

        Assert.That(source.Kind, Is.EqualTo(ArtifactSourceKind.FileZip));
        Assert.That(source.DisplayName, Is.EqualTo(Path.Combine(relocated, "archives", "sales-schema-1.0.zip")));
    }

    [Test]
    public void Open_Https_ForwardsCancellation()
    {
        var source = CatalogSource.FromHttps(new Uri("https://example.com/catalog"));
        var cancellationToken = new CancellationToken(canceled: true);

        var error = Assert.CatchAsync<OperationCanceledException>(() => Catalog.OpenAsync(source, cancellationToken));

        Assert.That(error!.CancellationToken, Is.EqualTo(cancellationToken));
    }

    [Test]
    public async Task Open_Embedded_ReturnsSnapshotAndReportsMissingResource()
    {
        var catalog = await Catalog.OpenAsync(CatalogSource.FromEmbeddedResource(GetType().Assembly, "catalog-1.0.json"));
        Assert.That(catalog.Artifacts, Has.Count.EqualTo(1));

        var error = Assert.ThrowsAsync<CatalogReadException>(async () =>
            await Catalog.OpenAsync(CatalogSource.FromEmbeddedResource(GetType().Assembly, "missing.json")));
        Assert.That(error!.Inspection.DiagnosticCode, Is.EqualTo(CatalogDiagnosticCode.ResourceNotFound));
    }
}
