using System.Text.Json;
using System.Text.Json.Nodes;

namespace Artiferry.Core.Testing;

public class MirrorMetadataTest
{
    [Test]
    public async Task Projection_FiltersSelectedMetadataWithoutChangingCatalogOrArchives()
    {
        using var root = new TestDirectory();
        var zip = ZipTestData.Create(("data.txt", "payload"));
        var requirements = JsonNode.Parse("""[{"type":"dotnet-tfm","anyOf":["net8.0"]}]""");
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path,
            [new("1.0", zip, requirements), new("1.1", zip), new("1.2", zip)], document =>
            {
                var artifacts = document["artifacts"]!;
                artifacts[0]!["metadata"] = JsonNode.Parse("""
                    {
                      "downloadUri": "https://upstream.example/download",
                      "catalogProvenance": "upstream",
                      "extensions": { "driver": { "revision": 7 } }
                    }
                    """);
                artifacts[1]!["metadata"] = new JsonObject { ["private"] = true };
            });
        var original = catalog.GetArtifact("sales-schema", "1.0").Metadata!.Value.GetRawText();
        var output = Path.Combine(root.Path, "mirror");
        var fetched = new List<ArtifactSource>();
        var projected = new List<ArtifactEntry>();
        var result = await catalog.Mirror()
            .WithMetadataProjection(entry =>
            {
                projected.Add(entry);
                if (entry.Metadata is not { } metadata || entry.Version == "1.1")
                    return null;

                return JsonSerializer.SerializeToElement(new { extensions = metadata.GetProperty("extensions") });
            })
            .WithFetcherFactory(source =>
            {
                fetched.Add(source);
                return new ArtifactFetcher(source);
            })
            .WriteTo(output).CreateAsync();

        Assert.That(projected, Is.EqualTo(catalog.Artifacts));
        Assert.That(fetched, Is.EqualTo(catalog.Artifacts.Select(entry => entry.GetSource())));
        var mirror = await Catalog.OpenAsync(CatalogSource.FromFile(result.CatalogPath));
        var first = mirror.GetArtifact("sales-schema", "1.0");
        var filtered = first.Metadata!.Value;
        Assert.That(filtered.EnumerateObject().Select(field => field.Name), Is.EqualTo(new[] { "extensions" }));
        Assert.That(filtered.GetProperty("extensions").GetProperty("driver").GetProperty("revision").GetInt32(), Is.EqualTo(7));
        Assert.That(first.Requirements.Single().AnyOf, Is.EqualTo(new[] { "net8.0" }));
        Assert.That(mirror.GetArtifact("sales-schema", "1.1").Metadata, Is.Null);
        Assert.That(mirror.GetArtifact("sales-schema", "1.2").Metadata, Is.Null);
        foreach (var entry in mirror.Artifacts)
        {
            var path = Path.Combine(output, "archives", entry.Artifact, entry.Version + ".zip");
            Assert.That(entry.GetSource().DisplayName, Is.EqualTo(path));
            Assert.That(entry.ArchiveDigest, Is.EqualTo(ArtifactTestData.Digest(zip)));
            Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(zip));
        }

        Assert.That(catalog.GetArtifact("sales-schema", "1.0").Metadata!.Value.GetRawText(), Is.EqualTo(original));
        var plain = await catalog.Mirror().WriteTo(Path.Combine(root.Path, "plain")).CreateAsync();
        var unfiltered = await Catalog.OpenAsync(CatalogSource.FromFile(plain.CatalogPath));
        Assert.That(unfiltered.GetArtifact("sales-schema", "1.0").Metadata!.Value.GetProperty("catalogProvenance").GetString(), Is.EqualTo("upstream"));
        Assert.That(unfiltered.GetArtifact("sales-schema", "1.1").Metadata!.Value.GetProperty("private").GetBoolean(), Is.True);
    }

    [TestCase("throw")]
    [TestCase("cancel")]
    [TestCase("invalid")]
    public async Task FailedProjection_LeavesNoStagingOrOutput(string failure)
    {
        using var root = new TestDirectory();
        var zip = ZipTestData.Create(("data.txt", "payload"));
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", zip), ("1.1", zip));
        using var cancellation = new CancellationTokenSource();
        var parent = Path.Combine(root.Path, "unpublished");
        var request = catalog.Mirror().WriteTo(Path.Combine(parent, "mirror"))
            .WithFetcherFactory(_ => throw new AssertionException("A failed projection must prevent fetching."));
        Assert.Throws<ArgumentNullException>(() => request.WithMetadataProjection(null!));
        var error = new InvalidOperationException("Projection failed.");
        request.WithMetadataProjection(entry =>
        {
            if (entry.Version == "1.0")
                return null;
            if (failure == "throw")
                throw error;
            if (failure == "invalid")
                return JsonSerializer.SerializeToElement(123);

            cancellation.Cancel();
            return null;
        });

        if (failure == "throw")
            Assert.That(Assert.ThrowsAsync<InvalidOperationException>(() => request.CreateAsync()), Is.SameAs(error));
        else if (failure == "invalid")
            Assert.ThrowsAsync<ArgumentException>(() => request.CreateAsync());
        else
            Assert.CatchAsync<OperationCanceledException>(() => request.CreateAsync(cancellation.Token));
        Assert.That(Directory.Exists(parent), Is.False);
    }
}
