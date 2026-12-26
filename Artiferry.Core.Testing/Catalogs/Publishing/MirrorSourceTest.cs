using System.Net;
using System.Text.Json.Nodes;

namespace Artiferry.Core.Testing;

public class MirrorSourceTest
{
    private static readonly Uri FirstUrl = new("https://upstream.example/download?asset=123&part=a%2Fb");
    private static readonly Uri SecondUrl = new("https://upstream.example/download?asset=456");

    [TestCase("direct")]
    [TestCase("named")]
    [TestCase("sole")]
    public async Task MixedSelections_UseExactSourcesAndPublishOnlyMirrorLocations(string mode)
    {
        using var root = new TestDirectory();
        var first = ZipTestData.Create(("data.txt", "first"));
        var second = ZipTestData.Create(("data.txt", "second"));
        var third = ZipTestData.Create(("data.txt", "third"));
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, [new("1.0", first), new("1.1", second), new("1.2", third)], document =>
        {
            if (mode == "sole")
                document.Remove("defaultSource");
            else
                document["sources"]!["alternate"] = document["sources"]!["offline"]!.DeepClone();
        });
        var firstSource = ArtifactSource.HttpsZip("sales-schema", "1.0", "sha256:" + ArtifactTestData.Digest(first)[7..].ToUpperInvariant(), FirstUrl);
        var secondSource = ArtifactSource.HttpsZip("sales-schema", "1.1", ArtifactTestData.Digest(second), SecondUrl);
        var fallback = catalog.GetArtifact("sales-schema", "1.2").GetSource(mode == "named" ? "alternate" : null);
        MirrorSelection[] selections =
        [
            new("sales-schema", "1.0") { Source = firstSource },
            new("sales-schema", "1.2"),
            new("sales-schema", "1.1") { Source = secondSource },
        ];
        var requests = new List<Uri>();
        using var client = new HttpClient(new StubHttpHandler((request, _) =>
        {
            requests.Add(request.RequestUri!);
            var bytes = request.RequestUri == FirstUrl ? first : second;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }));
        var selected = new List<ArtifactSource>();
        ArtifactFetcher CreateFetcher(ArtifactSource source)
        {
            selected.Add(source);
            return source.Kind == ArtifactSourceKind.HttpsZip ? new(source, client) : new(source);
        }

        var output = Path.Combine(root.Path, "mirror");
        MirrorResult result;
        if (mode == "direct")
        {
            result = await new ArtifactMirror(catalog, CreateFetcher).CreateAsync(MirrorTarget.Offline(output), selections);
        }
        else
        {
            var request = catalog.Mirror(selections).WithFetcherFactory(CreateFetcher).WriteTo(output);
            if (mode == "named")
                request.FromSource("alternate");
            result = await request.CreateAsync();
        }

        Assert.That(selected, Is.EqualTo(new[] { firstSource, fallback, secondSource }));
        Assert.That(requests, Is.EqualTo(new[] { FirstUrl, SecondUrl }));
        Assert.That(firstSource.DisplayName, Is.EqualTo("https://upstream.example/download"));
        var json = await File.ReadAllTextAsync(result.CatalogPath);
        Assert.That(json, Does.Not.Contain("upstream.example").And.Not.Contain("asset="));
        var copied = await Catalog.OpenAsync(CatalogSource.FromFile(result.CatalogPath));
        Assert.That(copied.Artifacts, Has.Count.EqualTo(3));
        foreach (var original in catalog.Artifacts)
        {
            var entry = copied.GetArtifact(original.Artifact, original.Version);
            var path = Path.Combine(output, "archives", entry.Artifact, entry.Version + ".zip");
            Assert.That(entry.GetSource().Location, Is.EqualTo(path));
            Assert.That(entry.ArchiveDigest, Is.EqualTo(original.ArchiveDigest));
            Assert.That(ArtifactTestData.Digest(await File.ReadAllBytesAsync(path)), Is.EqualTo(original.ArchiveDigest));
        }
    }

    [Test]
    public async Task NamedOciSource_UsesRegistryClientOnlyForEntriesWithoutOverrides()
    {
        using var root = new TestDirectory();
        var zip = ZipTestData.Create(("data.txt", "payload"));
        using var registry = new TestOciRegistry(zip);
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, [new("1.0", zip), new("1.1", zip)], document =>
        {
            document["sources"]!["oci"] = JsonNode.Parse(
                """{"type":"oci","base":"registry.example/artifacts","template":"{id}@{manifestDigest}"}""");
            document["artifacts"]![1]!["digests"]!["manifest"] = registry.ManifestDigest;
        });
        var source = ArtifactSource.HttpsZip("sales-schema", "1.0", registry.ArchiveDigest, FirstUrl);
        using var client = new HttpClient(new StubHttpHandler((request, _) =>
        {
            Assert.That(request.RequestUri, Is.EqualTo(FirstUrl));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) });
        }));
        var request = catalog.Mirror([new("sales-schema", "1.0") { Source = source }, new("sales-schema", "1.1")])
            .FromSource("oci").WithOciRegistryClient(new OciRegistryClient(registry.Transport))
            .WriteTo(Path.Combine(root.Path, "mirror"));
        Assert.Throws<ArgumentNullException>(() => request.WithFetcherFactory(null!));
        var result = await request.WithFetcherFactory(selected => new ArtifactFetcher(selected, client)).CreateAsync();

        Assert.That(registry.Requests, Has.Count.EqualTo(2));
        Assert.That((await Catalog.OpenAsync(CatalogSource.FromFile(result.CatalogPath))).Artifacts, Has.Count.EqualTo(2));
    }

    [Test]
    public void HttpsZip_RejectsInvalidIdentityLocationsAndDigests()
    {
        var digest = ArtifactTestData.Digest([1]);
        Assert.Throws<ArgumentException>(() => ArtifactSource.HttpsZip(" ", "1.0", digest, FirstUrl));
        Assert.Throws<ArgumentException>(() => ArtifactSource.HttpsZip("test", "", digest, FirstUrl));
        Assert.Throws<ArgumentNullException>(() => ArtifactSource.HttpsZip("test", "1.0", digest, null!));
        Assert.Throws<ArgumentException>(() => ArtifactSource.HttpsZip("test", "1.0", digest, new Uri("zip", UriKind.Relative)));
        Assert.Throws<ArgumentException>(() => ArtifactSource.HttpsZip("test", "1.0", digest, new Uri("http://upstream.example/test.zip")));
        foreach (var invalid in new[] { "", digest[7..], digest[..^1], digest + "a", digest[..^1] + "g", "sha512:" + digest[7..] })
            Assert.Throws<ArgumentException>(() => ArtifactSource.HttpsZip("test", "1.0", invalid, FirstUrl));
    }

    [TestCase("artifact")]
    [TestCase("version")]
    [TestCase("digest")]
    [TestCase("kind")]
    [TestCase("unknown")]
    public async Task InvalidLastSelection_RejectsEntireRequestBeforeFetching(string mismatch)
    {
        using var root = new TestDirectory();
        var zip = ZipTestData.Create(("file", "content"));
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", zip), ("1.1", zip));
        var entry = catalog.GetArtifact("sales-schema", "1.1");
        var source = mismatch == "kind" ? entry.GetSource() : ArtifactSource.HttpsZip(
            mismatch == "artifact" ? "SALES-SCHEMA" : entry.Artifact,
            mismatch == "version" ? "1.0" : entry.Version,
            mismatch == "digest" ? ArtifactTestData.Digest([0]) : entry.ArchiveDigest, SecondUrl);
        var parent = Path.Combine(root.Path, "unpublished");
        var request = catalog.Mirror([
            new("sales-schema", "1.0"),
            new("sales-schema", mismatch == "unknown" ? "9.0" : "1.1") { Source = source },
        ]).WithFetcherFactory(_ => throw new AssertionException("A fetcher was created before validation completed."))
            .WriteTo(Path.Combine(parent, "mirror"));

        var expected = mismatch == "unknown" ? typeof(KeyNotFoundException) : typeof(ArgumentException);
        Assert.ThrowsAsync(Is.TypeOf(expected), () => request.CreateAsync());
        Assert.That(Directory.Exists(parent), Is.False);
    }

    [TestCase("corrupt")]
    [TestCase("cancel")]
    [TestCase("substitute")]
    public async Task FailedOverride_AfterFirstCopy_DoesNotPublishPartialMirror(string failure)
    {
        using var root = new TestDirectory();
        var zip = ZipTestData.Create(("file", "content"));
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", zip), ("1.1", zip));
        var source = ArtifactSource.HttpsZip("sales-schema", "1.1", ArtifactTestData.Digest(zip), SecondUrl);
        using var cancellation = new CancellationTokenSource();
        var downloads = 0;
        using var client = new HttpClient(new StubHttpHandler((_, token) =>
        {
            downloads++;
            if (failure == "cancel")
                cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0]) });
        }));
        var mirror = new ArtifactMirror(catalog, selected =>
        {
            if (selected != source)
                return new ArtifactFetcher(selected);
            return failure == "substitute" ? new ArtifactFetcher(catalog.GetArtifact("sales-schema", "1.1").GetSource())
                : new ArtifactFetcher(selected, client);
        });
        var target = MirrorTarget.Offline(Path.Combine(root.Path, "mirror"));
        Task<MirrorResult> CreateAsync() => mirror.CreateAsync(target,
            [new("sales-schema", "1.0"), new("sales-schema", "1.1") { Source = source }], cancellation.Token);

        if (failure == "cancel")
            Assert.CatchAsync<OperationCanceledException>(() => CreateAsync());
        else if (failure == "substitute")
            Assert.ThrowsAsync<InvalidOperationException>(() => CreateAsync());
        else
            Assert.That(Assert.ThrowsAsync<ArtifactArchiveException>(() => CreateAsync())!.Code, Is.EqualTo(ArtifactArchiveError.DigestMismatch));
        Assert.That(downloads, Is.EqualTo(failure == "substitute" ? 0 : 1));
        Assert.That(Directory.Exists(target.Directory), Is.False);
        Assert.That(Directory.GetDirectories(root.Path, "artiferry-stage-*"), Is.Empty);
    }
}
