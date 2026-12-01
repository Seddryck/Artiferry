using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Artiferry.Core.Testing;

public class OciManifestValidationTest
{
    private const string ConnectorType = "application/vnd.duburl.connector.v1";

    [TestCase(ConnectorType, 2, null)]
    [TestCase("application/vnd.example.other", 2, "artifact-type")]
    [TestCase(ConnectorType, 1, "extension-revision")]
    public async Task Fetch_UsesArtifactTypeAndNestedExtensionChecks(string artifactType, int revision, string? violationCode)
    {
        byte[] archive = [1, 2, 3];
        var archiveDigest = ArtifactFetcherTest.Digest(archive);
        var manifest = CreateManifest(archiveDigest, archive.Length, artifactType, revision);
        var manifestDigest = ArtifactFetcherTest.Digest(manifest);
        var requests = new List<string>();
        using var client = CreateRegistry(manifest, manifestDigest, archive, archiveDigest, requests);
        var source = new ArtifactSource("oci", ArtifactSourceKind.Oci, "test", "1.0", archiveDigest,
            "registry.example/artifacts/test", manifestDigest);
        var fetcher = new ArtifactFetcher(source, new OciRegistryClient(client))
            .AddOciManifestValidation(
                json => json.TryGetProperty("artifactType", out var type) && type.GetString() == ConnectorType,
                "artifact-type", "Expected a DubUrl connector pack.")
            .AddOciManifestValidation(async (json, token) =>
            {
                await Task.Yield();
                token.ThrowIfCancellationRequested();
                return json.GetProperty("extensions").GetProperty("connector").GetProperty("revision").GetInt32() >= 2
                    ? []
                    : [new ArtifactViolation("extension-revision", "The connector extension requires revision 2 or later.")];
            });

        if (violationCode is null)
        {
            await using var fetched = await fetcher.FetchAsync();
            Assert.That(fetched.ReadByte(), Is.EqualTo(1));
            Assert.That(requests, Is.EqualTo(new[]
            {
                $"/v2/artifacts/test/manifests/{manifestDigest}",
                $"/v2/artifacts/test/blobs/{archiveDigest}",
            }));
        }
        else
        {
            var failure = Assert.ThrowsAsync<ArtifactValidationException>(async () => await fetcher.FetchAsync());
            Assert.That(failure!.Violations.Select(violation => violation.Code), Is.EqualTo(new[] { violationCode }));
            Assert.That(requests, Is.EqualTo(new[] { $"/v2/artifacts/test/manifests/{manifestDigest}" }));
        }
    }

    [Test]
    public void Fetch_DoesNotRunChecksOnManifestWithWrongDigest()
    {
        byte[] archive = [1, 2, 3];
        var archiveDigest = ArtifactFetcherTest.Digest(archive);
        var manifest = CreateManifest(archiveDigest, archive.Length, ConnectorType, 2);
        var manifestDigest = ArtifactFetcherTest.Digest([42]);
        var requests = new List<string>();
        using var client = CreateRegistry(manifest, manifestDigest, archive, archiveDigest, requests);
        var source = new ArtifactSource("oci", ArtifactSourceKind.Oci, "test", "1.0", archiveDigest,
            "registry.example/artifacts/test", manifestDigest);
        var validationRan = false;
        var fetcher = new ArtifactFetcher(source, new OciRegistryClient(client)).AddOciManifestValidation(_ =>
        {
            validationRan = true;
            return true;
        }, "test", "Test validation failed.");

        Assert.ThrowsAsync<InvalidDataException>(async () => await fetcher.FetchAsync());
        Assert.That(validationRan, Is.False);
        Assert.That(requests, Is.EqualTo(new[] { $"/v2/artifacts/test/manifests/{manifestDigest}" }));
    }

    private static byte[] CreateManifest(string archiveDigest, int length, string artifactType, int revision)
        => JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 2,
            artifactType,
            layers = new[] { new { mediaType = "application/zip", digest = archiveDigest, size = length } },
            extensions = new { connector = new { revision } },
        });

    private static HttpClient CreateRegistry(
        byte[] manifest, string manifestDigest, byte[] archive, string archiveDigest, List<string> requests)
        => new(new StubHttpHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            requests.Add(path);
            var isManifest = path.Contains("/manifests/", StringComparison.Ordinal);

            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(isManifest ? manifest : archive),
            };
            response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(
                isManifest ? "application/vnd.oci.image.manifest.v1+json" : "application/octet-stream");
            response.Headers.Add("Docker-Content-Digest", isManifest ? manifestDigest : archiveDigest);
            return Task.FromResult(response);
        }));
}
