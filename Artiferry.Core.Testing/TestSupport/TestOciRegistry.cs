using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Artiferry.Core.Testing;

internal sealed class TestOciRegistry : IDisposable
{
    private readonly byte[] archive;
    private readonly byte[] manifest;

    internal TestOciRegistry(byte[] archive, byte[]? manifest = null, string? manifestDigest = null)
    {
        this.archive = archive;
        ArchiveDigest = ArtifactTestData.Digest(archive);
        this.manifest = manifest ?? CreateManifest(archive);
        ManifestDigest = manifestDigest ?? ArtifactTestData.Digest(this.manifest);
        Transport = new HttpClient(new StubHttpHandler((request, _) => Task.FromResult(Respond(request))));
    }

    internal string ArchiveDigest { get; }

    internal string ManifestDigest { get; }

    internal HttpClient Transport { get; }

    internal List<string> Requests { get; } = [];

    internal bool RequireAuthentication { get; init; }

    internal bool MissingManifest { get; init; }

    internal byte[]? BlobOverride { get; init; }

    internal bool Available { get; set; } = true;

    public void Dispose() => Transport.Dispose();

    internal static byte[] CreateManifest(byte[] archive, string? artifactType = null, int revision = 2)
    {
        var layer = new { mediaType = "application/zip", digest = ArtifactTestData.Digest(archive), size = archive.Length };
        var json = new JsonObject
        {
            ["schemaVersion"] = 2,
            ["layers"] = JsonSerializer.SerializeToNode(new[] { layer }),
        };
        if (artifactType is not null)
        {
            json["artifactType"] = artifactType;
            json["extensions"] = JsonSerializer.SerializeToNode(new { connector = new { revision } });
        }

        return JsonSerializer.SerializeToUtf8Bytes(json);
    }

    internal static TestOciRegistry AuthenticatedConnector(string artifactType)
    {
        var zip = ZipTestData.Create(("connector.txt", "payload"));
        return new(zip, CreateManifest(zip, artifactType)) { RequireAuthentication = true };
    }

    internal ArtifactFetcher CreateFetcher()
        => new(new ArtifactSource("oci", ArtifactSourceKind.Oci, "test", "1.0", ArchiveDigest,
            "registry.example/artifacts/test", ManifestDigest), new OciRegistryClient(Transport));

    internal async Task<Catalog> CreateCatalogAsync(string directory, string version)
    {
        var document = JsonNode.Parse(ArtifactTestData.ExampleBytes())!;
        var entry = document["artifacts"]![0]!;
        entry["version"] = version;
        entry["digests"]!["archive"] = ArchiveDigest;
        entry["digests"]!["manifest"] = ManifestDigest;
        var path = Path.Combine(directory, "catalog.json");
        await File.WriteAllTextAsync(path, document.ToJsonString());
        return await Catalog.OpenAsync(CatalogSource.FromFile(path));
    }

    private HttpResponseMessage Respond(HttpRequestMessage request)
    {
        if (!Available)
            throw new HttpRequestException("The upstream registry is offline.");
        if (RequireAuthentication && request.Headers.Authorization?.Scheme != "Basic")
        {
            var challenge = new HttpResponseMessage(HttpStatusCode.Unauthorized);
            challenge.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Basic", @"realm=""registry"""));
            return challenge;
        }

        var path = request.RequestUri!.AbsolutePath;
        Requests.Add(path);
        var isManifest = path.Contains("/manifests/", StringComparison.Ordinal);
        if (isManifest && MissingManifest)
            return new HttpResponseMessage(HttpStatusCode.NotFound);

        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(isManifest ? manifest : BlobOverride ?? archive),
        };
        response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(
            isManifest ? "application/vnd.oci.image.manifest.v1+json" : "application/octet-stream");
        response.Headers.Add("Docker-Content-Digest", isManifest ? ManifestDigest : ArchiveDigest);
        return response;
    }
}
