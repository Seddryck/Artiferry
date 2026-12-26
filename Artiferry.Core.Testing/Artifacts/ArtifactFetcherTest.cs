using System.Net;
using System.Text.Json;

namespace Artiferry.Core.Testing;

public class ArtifactFetcherTest
{
    [Test]
    public async Task Fetch_Local_ReturnsVerifiedReadOnlyStreamAndDeletesBackingFile()
    {
        using var directory = new TestDirectory();
        var archive = Path.Combine(directory.Path, "archive.zip");
        byte[] content = [1, 2, 3];
        await File.WriteAllBytesAsync(archive, content);
        var source = new ArtifactSource("local", ArtifactSourceKind.FileZip, "test", "1.0", ArtifactTestData.Digest(content), archive, null);

        var result = await new ArtifactFetcher(source).FetchAsync();
        var backing = ((VerifiedArchiveStream)result).BackingPath;
        await using (result)
        {
            Assert.That(result.CanWrite, Is.False);
            Assert.That(result.Position, Is.Zero);
            using var copy = new MemoryStream();
            await result.CopyToAsync(copy);
            Assert.That(copy.ToArray(), Is.EqualTo(content));
        }

        Assert.That(File.Exists(backing), Is.False);
        await File.WriteAllBytesAsync(archive, [4, 5]);
        Assert.ThrowsAsync<ArtifactArchiveException>(async () => await new ArtifactFetcher(source).FetchAsync());
        File.Delete(archive);
        Assert.ThrowsAsync<FileNotFoundException>(async () => await new ArtifactFetcher(source).FetchAsync());
    }

    [Test]
    public async Task Fetch_Https_VerifiesCatalogDigest()
    {
        byte[] content = [1, 2, 3];
        using var client = new HttpClient(new StubHttpHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) })));
        var source = new ArtifactSource("releases", ArtifactSourceKind.HttpsZip, "test", "1.0", ArtifactTestData.Digest(content), "https://example.com/test.zip", null);

        await using var stream = await new ArtifactFetcher(source, client).FetchAsync();

        Assert.That(stream.ReadByte(), Is.EqualTo(1));
        Assert.Throws<ArgumentException>(() => new ArtifactFetcher(source));
        var missingDigest = new ArtifactSource("releases", ArtifactSourceKind.HttpsZip, "test", "1.0", string.Empty, source.Location, null);
        Assert.Throws<ArgumentException>(() => new ArtifactFetcher(missingDigest, client));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Fetch_Oci_SelectsLayerAndVerifiesBlob(bool mismatch)
    {
        byte[] archive = [1, 2, 3];
        using var registry = new TestOciRegistry(archive) { BlobOverride = mismatch ? [3, 2, 1] : null };
        var fetcher = registry.CreateFetcher();
        if (mismatch)
        {
            var error = Assert.ThrowsAsync<ArtifactArchiveException>(async () => await fetcher.FetchAsync());
            Assert.That(error!.Code, Is.EqualTo(ArtifactArchiveError.DigestMismatch));
        }
        else
        {
            await using var stream = await fetcher.FetchAsync();
            Assert.That(stream.ReadByte(), Is.EqualTo(1));
        }
        Assert.That(registry.Requests, Is.EqualTo(new[]
        {
            $"/v2/artifacts/test/manifests/{registry.ManifestDigest}",
            $"/v2/artifacts/test/blobs/{registry.ArchiveDigest}",
        }));
    }

    [Test]
    public void Fetch_Https_ReportsRequestFailureAndCancellation()
    {
        using var client = new HttpClient(new StubHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))));
        var source = new ArtifactSource("releases", ArtifactSourceKind.HttpsZip, "test", "1.0", ArtifactTestData.Digest([1]), "https://example.com/test.zip", null);
        var fetcher = new ArtifactFetcher(source, client);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.CatchAsync<HttpRequestException>(async () => await fetcher.FetchAsync());
        Assert.CatchAsync<OperationCanceledException>(async () => await fetcher.FetchAsync(cancellation.Token));
    }

    [TestCase("malformed")]
    [TestCase("ambiguous")]
    [TestCase("missing-payload")]
    [TestCase("wrong-media-type")]
    [TestCase("wrong-digest")]
    [TestCase("missing-digest")]
    [TestCase("missing-remote-manifest")]
    public void Fetch_Oci_ReportsManifestAndRegistryFailures(string scenario)
    {
        var zipDigest = ArtifactTestData.Digest([1]);
        var descriptor = new { mediaType = "application/zip", digest = zipDigest, size = 1 };
        var manifest = scenario switch
        {
            "malformed" => "not json"u8.ToArray(),
            "ambiguous" => JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 2, layers = new[] { descriptor, descriptor } }),
            "wrong-media-type" => JsonSerializer.SerializeToUtf8Bytes(new
                { schemaVersion = 2, layers = new[] { new { mediaType = "application/octet-stream", digest = zipDigest, size = 1 } } }),
            "wrong-digest" => JsonSerializer.SerializeToUtf8Bytes(new
                { schemaVersion = 2, layers = new[] { new { mediaType = "application/zip", digest = ArtifactTestData.Digest([2]), size = 1 } } }),
            "missing-digest" => JsonSerializer.SerializeToUtf8Bytes(new
                { schemaVersion = 2, layers = new[] { new { mediaType = "application/zip", size = 1 } } }),
            _ => JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 2, layers = Array.Empty<object>() }),
        };
        using var registry = new TestOciRegistry([1], manifest) { MissingManifest = scenario == "missing-remote-manifest" };
        var fetcher = registry.CreateFetcher();

        if (scenario == "missing-remote-manifest")
        {
            var error = Assert.CatchAsync<HttpRequestException>(async () => await fetcher.FetchAsync());
            Assert.That(error!.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        }
        else
        {
            Assert.ThrowsAsync<InvalidDataException>(async () => await fetcher.FetchAsync());
        }

        Assert.That(registry.Requests, Has.Count.EqualTo(1));
    }
}
