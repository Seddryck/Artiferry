using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Artiferry.Core.Testing;

public class ArtifactMirrorTest
{
    [Test]
    public async Task Mirror_Offline_ExactVersionsAndDigestsSurviveRelocation()
    {
        using var root = new TestDirectory();
        var old = ZipTestData.Create(("old.txt", "old"));
        var wanted = ZipTestData.Create(("wanted.txt", "wanted"));
        var next = ZipTestData.Create(("next.txt", "next"));
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", old), ("1.1", wanted), ("2.0", next));
        var mirror = new ArtifactMirror(catalog, source => new ArtifactFetcher(source));
        var output = Path.Combine(root.Path, "mirror");
        var relocated = Path.Combine(root.Path, "relocated");

        var result = await mirror.CreateAsync(MirrorTarget.Offline(output),
            [new("sales-schema", "1.1"), new("sales-schema", "2.0")]);
        Directory.Move(output, relocated);

        var copied = await new CatalogReader().ReadAsync(CatalogSource.FromFile(Path.Combine(relocated, Path.GetFileName(result.CatalogPath))));
        var mirrored = copied.GetArtifact("sales-schema", "1.1");
        Assert.That(copied.GetVersions("sales-schema"), Is.EqualTo(new[] { "1.1", "2.0" }));
        Assert.That(mirrored.ArchiveDigest, Is.EqualTo(catalog.GetArtifact("sales-schema", "1.1").ArchiveDigest));

        await using var stream = await new ArtifactFetcher(mirrored.GetSource()).FetchAsync();
        using var actual = new MemoryStream();
        await stream.CopyToAsync(actual);
        Assert.That(actual.ToArray(), Is.EqualTo(wanted));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Mirror_FromOci_HttpsCatalogFetchesWithoutTheRegistry(bool useFluentApi)
    {
        using var root = new TestDirectory();
        var zip = ZipTestData.Create(("artifact.txt", "mirrored"));
        var zipDigest = ArtifactFetcherTest.Digest(zip);
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 2,
            layers = new[] { new { mediaType = "application/zip", digest = zipDigest, size = zip.Length } },
        });
        var manifestDigest = ArtifactFetcherTest.Digest(manifest);
        var upstream = new
        {
            schemaVersion = "1.0",
            sources = new
            {
                oci = new { type = "oci", @base = "registry.example/artifacts", template = "{id}@{manifestDigest}" },
                offline = new { type = "file-zip", @base = "./archives", template = "{id}/{version}.zip" },
            },
            defaultSource = useFluentApi ? "offline" : "oci",
            artifacts = new[]
            {
                new { artifact = "sales-schema", version = "1.0", digests = new { archive = zipDigest, manifest = manifestDigest } },
            },
        };
        var path = Path.Combine(root.Path, "upstream.json");
        await File.WriteAllBytesAsync(path, JsonSerializer.SerializeToUtf8Bytes(upstream));
        var catalog = await new CatalogReader().ReadAsync(CatalogSource.FromFile(path));
        var registryRequests = 0;
        var registryAvailable = true;
        using var registryClient = new HttpClient(new StubHttpHandler((request, _) =>
        {
            registryRequests++;
            if (!registryAvailable)
                throw new HttpRequestException("The upstream registry is offline.");

            var isManifest = request.RequestUri!.AbsolutePath.Contains("/manifests/", StringComparison.Ordinal);
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(isManifest ? manifest : zip),
            };
            response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(
                isManifest ? "application/vnd.oci.image.manifest.v1+json" : "application/octet-stream");
            response.Headers.Add("Docker-Content-Digest", isManifest ? manifestDigest : zipDigest);
            return Task.FromResult(response);
        }));
        var mirror = new ArtifactMirror(catalog, source => new ArtifactFetcher(source, new OciRegistryClient(registryClient)));
        var output = Path.Combine(root.Path, "mirror");
        var result = useFluentApi
            ? await catalog.Mirror("sales-schema", "1.0")
                .FromSource("oci")
                .WithOciRegistryClient(new OciRegistryClient(registryClient))
                .WithCatalogLocation(CatalogSource.FromHttps(new Uri("https://mirror.example/releases/artifacts/connectors.json")))
                .WriteTo(output)
                .CreateAsync()
            : await mirror.CreateAsync(MirrorTarget.Https(output, new Uri("https://mirror.example/releases/artifacts")),
                [new("sales-schema", "1.0")]);
        Assert.That(result.CatalogPath, Is.EqualTo(Path.Combine(output, useFluentApi ? "connectors.json" : "catalog.json")));
        using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(result.CatalogPath));
        var emitted = document.RootElement.GetProperty("artifacts")[0];
        Assert.That(emitted.GetProperty("digests").TryGetProperty("manifest", out _), Is.False);
        Assert.That(emitted.TryGetProperty("metadata", out _), Is.False);
        Assert.That(emitted.TryGetProperty("requires", out _), Is.False);
        registryAvailable = false;

        var mirrored = await new CatalogReader().ReadAsync(CatalogSource.FromFile(result.CatalogPath));
        using var mirrorClient = new HttpClient(new StubHttpHandler((request, _) =>
        {
            Assert.That(request.RequestUri!.AbsoluteUri, Is.EqualTo("https://mirror.example/releases/artifacts/archives/sales-schema/1.0.zip"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(File.OpenRead(Path.Combine(output, "archives", "sales-schema", "1.0.zip"))),
            });
        }));
        await using var stream = await new ArtifactFetcher(mirrored.GetArtifact("sales-schema", "1.0").GetSource(), mirrorClient).FetchAsync();
        using var actual = new MemoryStream();
        await stream.CopyToAsync(actual);

        Assert.That(actual.ToArray(), Is.EqualTo(zip));
        Assert.That(registryRequests, Is.EqualTo(2));
    }

    [TestCase("all", "1.0,1.1")]
    [TestCase("artifact", "1.0,1.1")]
    [TestCase("exact", "1.0")]
    [TestCase("list", "1.1")]
    public async Task Mirror_FluentSelection_CreatesTheRequestedOfflineCatalog(string selection, string expectedVersions)
    {
        using var root = new TestDirectory();
        var zip = ZipTestData.Create(("test.txt", "contents"));
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", zip), ("1.1", zip));
        var request = selection switch
        {
            "all" => catalog.Mirror(),
            "artifact" => catalog.Mirror("sales-schema"),
            "exact" => catalog.Mirror("sales-schema", "1.0"),
            _ => catalog.Mirror([new("sales-schema", "1.1")]),
        };
        var output = Path.Combine(root.Path, "mirror");
        var path = Path.Combine(output, selection == "all" ? "catalog.json" : "connectors.json");
        var result = await (selection == "all" ? request.WriteTo(output) : request.WithCatalogLocation(CatalogSource.FromFile(path)))
            .CreateAsync();

        Assert.That(result.CatalogPath, Is.EqualTo(path));
        var mirrored = await Catalog.OpenAsync(CatalogSource.FromFile(path));
        Assert.That(mirrored.GetVersions("sales-schema"), Is.EqualTo(expectedVersions.Split(',')));
        foreach (var entry in mirrored.Artifacts)
            Assert.That(entry.GetSource().Location, Is.EqualTo(Path.Combine(output, "archives", entry.Artifact, entry.Version + ".zip")));
    }

    [Test]
    public async Task Mirror_UnavailableSource_ReportsEveryAffectedEntryBeforeCreatingOutput()
    {
        using var root = new TestDirectory();
        var zip = ZipTestData.Create(("test.txt", "contents"));
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", zip), ("1.1", zip));
        var output = Path.Combine(root.Path, "mirror");

        var failure = Assert.ThrowsAsync<AggregateException>(() =>
            catalog.Mirror().FromSource("missing").WriteTo(output).CreateAsync());

        Assert.That(failure!.InnerExceptions.Select(exception => exception.Message),
            Is.EqualTo(new[]
            {
                "Cannot resolve the mirror source for 'sales-schema' version '1.0'. The selected source is unavailable for this artifact.",
                "Cannot resolve the mirror source for 'sales-schema' version '1.1'. The selected source is unavailable for this artifact.",
            }));
        Assert.That(Directory.Exists(output), Is.False);
    }

    [TestCase("empty selection")]
    [TestCase("missing output")]
    [TestCase("missing filename")]
    [TestCase("encoded separator")]
    public async Task Mirror_FluentInvalidRequest_LeavesDestinationUnpublished(string failure)
    {
        using var root = new TestDirectory();
        var zip = ZipTestData.Create(("test.txt", "contents"));
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", zip));
        var output = Path.Combine(root.Path, "mirror");

        var request = failure switch
        {
            "empty selection" => catalog.Mirror(Array.Empty<MirrorSelection>()).WriteTo(output),
            "missing output" => catalog.Mirror().WithCatalogLocation(CatalogSource.FromHttps(new Uri("https://mirror.example/catalog.json"))),
            "missing filename" => catalog.Mirror().WithCatalogLocation(CatalogSource.FromHttps(new Uri("https://mirror.example/releases/"))).WriteTo(output),
            _ => catalog.Mirror().WithCatalogLocation(CatalogSource.FromHttps(new Uri("https://mirror.example/releases/path%2Fcatalog.json"))).WriteTo(output),
        };

        Assert.ThrowsAsync(Is.TypeOf(failure == "missing output" ? typeof(InvalidOperationException) : typeof(ArgumentException)),
            async () => await request.CreateAsync());
        Assert.That(Directory.Exists(output), Is.False);
    }

    [TestCase("missing")]
    [TestCase("digest")]
    [TestCase("cancelled")]
    public async Task Mirror_OnFailure_DoesNotPublishPartialBundle(string failure)
    {
        using var root = new TestDirectory();
        var zip = ZipTestData.Create(("artifact.txt", "contents"));
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", zip), ("1.1", zip));
        var output = Path.Combine(root.Path, "mirror");
        using var cancellation = new CancellationTokenSource();
        if (failure == "digest")
            await File.WriteAllBytesAsync(Path.Combine(root.Path, "archives", "sales-schema-1.1.zip"), [0]);

        var mirror = new ArtifactMirror(catalog, source =>
        {
            if (failure == "cancelled" && source.Version == "1.1")
                cancellation.Cancel();
            return new ArtifactFetcher(source);
        });
        var expected = failure switch
        {
            "missing" => typeof(KeyNotFoundException),
            "digest" => typeof(ArtifactArchiveException),
            _ => typeof(OperationCanceledException),
        };

        Assert.ThrowsAsync(Is.InstanceOf(expected), async () => await mirror.CreateAsync(MirrorTarget.Offline(output),
            [new("sales-schema", "1.0"), new("sales-schema", failure == "missing" ? "9.0" : "1.1")], cancellation.Token));
        Assert.That(Directory.Exists(output), Is.False);
        Assert.That(Directory.GetDirectories(root.Path, "artiferry-stage-*"), Is.Empty);
    }
}
