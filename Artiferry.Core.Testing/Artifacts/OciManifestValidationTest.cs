using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using OrasProject.Oras.Registry.Remote.Auth;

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

    [TestCase(true)]
    [TestCase(false)]
    public async Task FluentInstallAndValidation_UseAuthenticatedSourceAndManifestChecks(bool accepted)
    {
        using var root = new TestDirectory();
        var archive = ZipTestData.Create(("connector.txt", "payload"));
        var archiveDigest = ArtifactFetcherTest.Digest(archive);
        var manifest = CreateManifest(archiveDigest, archive.Length, ConnectorType, 2);
        var manifestDigest = ArtifactFetcherTest.Digest(manifest);
        var requests = new List<string>();
        using var transport = CreateRegistry(manifest, manifestDigest, archive, archiveDigest, requests, requireAuthentication: true);
        var credentials = new SingleRegistryCredentialProvider("registry.example", new Credential("test-user", "fixture", null, null));
        var catalogJson = JsonNode.Parse(CatalogDocumentTest.ExampleBytes())!;
        catalogJson["artifacts"]![0]!["digests"]!["archive"] = archiveDigest;
        catalogJson["artifacts"]![0]!["digests"]!["manifest"] = manifestDigest;
        var catalogPath = Path.Combine(root.Path, "catalog.json");
        await File.WriteAllTextAsync(catalogPath, catalogJson.ToJsonString());
        var catalog = await Catalog.OpenAsync(CatalogSource.FromFile(catalogPath));
        var destination = Path.Combine(root.Path, "installed");
        var manifestChecks = 0;
        var request = catalog.Artifact("sales-schema")
            .WithOciRegistryClient(new OciRegistryClient(transport, credentials))
            .AddOciManifestValidation(json => accepted && json.GetProperty("artifactType").GetString() == ConnectorType,
                "artifact-type", "Unexpected artifact type.")
            .FromSource("oci")
            .AddOciManifestValidation((_, _) =>
            {
                manifestChecks++;
                return ValueTask.FromResult<IReadOnlyList<ArtifactViolation>>([]);
            });

        var manifestPath = $"/v2/artifacts/sales-schema/manifests/{manifestDigest}";
        var blobPath = $"/v2/artifacts/sales-schema/blobs/{archiveDigest}";
        if (accepted)
        {
            await request.ValidateAsync();
            Assert.That(Directory.Exists(destination), Is.False);
            var receipt = await request.InstallAsync(destination);
            Assert.That(receipt.Source, Is.EqualTo("oci"));
            Assert.That(await File.ReadAllTextAsync(Path.Combine(destination, "connector.txt")), Is.EqualTo("payload"));
            Assert.That(requests, Is.EqualTo(new[] { manifestPath, blobPath, manifestPath, blobPath }));
        }
        else
        {
            var validation = Assert.ThrowsAsync<ArtifactValidationException>(() => request.ValidateAsync());
            var install = Assert.ThrowsAsync<ArtifactValidationException>(() => request.InstallAsync(destination));
            Assert.That(validation!.Violations.Single(), Is.EqualTo(new ArtifactViolation("artifact-type", "Unexpected artifact type.")));
            Assert.That(install!.Violations, Is.EqualTo(validation.Violations));
            Assert.That(Directory.Exists(destination), Is.False);
            Assert.That(requests, Is.EqualTo(new[] { manifestPath, manifestPath }));
        }

        Assert.That(manifestChecks, Is.EqualTo(2));
    }

    [TestCase(false, true)]
    [TestCase(false, false)]
    [TestCase(true, true)]
    [TestCase(true, false)]
    public async Task FluentUpdate_UsesNamedAuthenticatedSourceAndManifestChecks(bool applyPlan, bool accepted)
    {
        using var root = new TestDirectory();
        var archive = ZipTestData.Create(("connector.txt", "payload"));
        var archiveDigest = ArtifactFetcherTest.Digest(archive);
        var manifest = CreateManifest(archiveDigest, archive.Length, ConnectorType, 2);
        var manifestDigest = ArtifactFetcherTest.Digest(manifest);
        var requests = new List<string>();
        using var transport = CreateRegistry(manifest, manifestDigest, archive, archiveDigest, requests, requireAuthentication: true);
        var credentials = new SingleRegistryCredentialProvider("registry.example", new Credential("test-user", "fixture", null, null));
        var catalogJson = JsonNode.Parse(CatalogDocumentTest.ExampleBytes())!;
        catalogJson["artifacts"]![0]!["version"] = "2.0";
        catalogJson["artifacts"]![0]!["digests"]!["archive"] = archiveDigest;
        catalogJson["artifacts"]![0]!["digests"]!["manifest"] = manifestDigest;
        var catalogPath = Path.Combine(root.Path, "catalog.json");
        await File.WriteAllTextAsync(catalogPath, catalogJson.ToJsonString());
        var catalog = await Catalog.OpenAsync(CatalogSource.FromFile(catalogPath));
        var inventory = await Inventory.OpenAsync(Path.Combine(root.Path, "inventory.json"));
        var destination = Directory.CreateDirectory(Path.Combine(root.Path, "installed")).FullName;
        var previousFile = Path.Combine(destination, "previous.txt");
        await File.WriteAllTextAsync(previousFile, "old");
        var current = new InstallationReceipt("sales-schema", "1.0", "releases", destination);
        await inventory.RecordAsync(current);
        var manifestChecks = 0;
        var request = inventory.Artifact("sales-schema")
            .FromSource("oci")
            .WithOciRegistryClient(new OciRegistryClient(transport, credentials))
            .AddOciManifestValidation((json, _) =>
            {
                manifestChecks++;
                return ValueTask.FromResult<IReadOnlyList<ArtifactViolation>>(
                    accepted && json.GetProperty("artifactType").GetString() == ConnectorType
                        ? [] : [new ArtifactViolation("artifact-type", "Unexpected artifact type.")]);
            });

        var plan = await request.PlanAsync(catalog);
        Assert.That(plan.Current, Is.EqualTo(current));
        Assert.That(plan.Target?.Name, Is.EqualTo("oci"));
        Assert.That(plan.Target?.Version, Is.EqualTo("2.0"));
        Assert.That(requests, Is.Empty);
        Assert.That(manifestChecks, Is.Zero);

        using var unused = new HttpClient(new StubHttpHandler((_, _) => throw new AssertionException("Client changed after planning.")));
        if (applyPlan)
        {
            request.FromSource("releases").WithOciRegistryClient(new OciRegistryClient(unused))
                .AddOciManifestValidation(_ => false, "added-after-plan", "Later validation.");
        }

        var manifestPath = $"/v2/artifacts/sales-schema/manifests/{manifestDigest}";
        if (accepted)
        {
            var updated = await RunUpdateAsync();
            Assert.That(updated, Is.EqualTo(current with { Version = "2.0", Source = "oci" }));
            Assert.That(await inventory.FindAsync(destination), Is.EqualTo(updated));
            Assert.That(File.Exists(previousFile), Is.False);
            Assert.That(await File.ReadAllTextAsync(Path.Combine(destination, "connector.txt")), Is.EqualTo("payload"));
            Assert.That(requests, Is.EqualTo(new[] { manifestPath, $"/v2/artifacts/sales-schema/blobs/{archiveDigest}" }));
        }
        else
        {
            var failure = Assert.ThrowsAsync<ArtifactValidationException>(() => RunUpdateAsync());
            Assert.That(failure!.Violations.Single().Code, Is.EqualTo("artifact-type"));
            Assert.That(await inventory.FindAsync(destination), Is.EqualTo(current));
            Assert.That(await File.ReadAllTextAsync(previousFile), Is.EqualTo("old"));
            Assert.That(requests, Is.EqualTo(new[] { manifestPath }));
        }

        Assert.That(manifestChecks, Is.EqualTo(1));

        Task<InstallationReceipt> RunUpdateAsync()
            => applyPlan ? new ArtifactUpdater(catalog, inventory).ApplyAsync(plan) : request.UpdateAsync(catalog);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Checks_CollectFailuresInOrderAndDeferNewRegistrations(bool onManifest)
    {
        using var scenario = new ValidationScenario(onManifest);
        var first = new ArtifactViolation("first", "First", "item.txt");
        var last = new ArtifactViolation("last", "Last");
        scenario.Add(_ =>
        {
            scenario.Add(_ => Findings(new ArtifactViolation("next", "Next execution")));
            return Findings(first);
        });
        scenario.Add(_ => throw new OperationCanceledException("Local cancellation"));
        scenario.Add(_ => ValueTask.FromException<IReadOnlyList<ArtifactViolation>>(new TaskCanceledException("Local timeout")));
        scenario.Add(_ => throw new InvalidOperationException("Synchronous error"));
        scenario.Add(async _ =>
        {
            await Task.Yield();
            throw new InvalidDataException("Asynchronous error");
        });
        scenario.Add(_ => Findings(last));

        var errors = Assert.ThrowsAsync<ArtifactValidationException>(() => scenario.ValidateAsync())!.Violations;

        Assert.That(errors.Select(error => error.Code), Is.EqualTo(new[]
        {
            "first", "validation-error", "validation-error", "validation-error", "validation-error", "last",
        }));
        Assert.That(errors[0], Is.EqualTo(first));
        Assert.That(errors[1].Message, Does.Contain("Local cancellation"));
        Assert.That(errors[2].Message, Does.Contain("Local timeout"));
        Assert.That(errors[3].Message, Does.Contain("Synchronous error"));
        Assert.That(errors[4].Message, Does.Contain("Asynchronous error"));
        Assert.That(errors[5], Is.EqualTo(last));
        var again = Assert.ThrowsAsync<ArtifactValidationException>(() => scenario.ValidateAsync())!.Violations;
        Assert.That(again.Select(error => error.Code), Is.EqualTo(errors.Select(error => error.Code).Append("next")));
        Assert.That(scenario.BlobRequests, Is.EqualTo(onManifest ? 0 : 2));
    }

    [Test]
    public void Checks_CallerCancellationWinsOverFindings([Values] bool onManifest,
        [Values("before", "between", "throw", "last")] string when)
    {
        using var scenario = new ValidationScenario(onManifest);
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        scenario.Add(_ =>
        {
            calls++;
            return Findings(new ArtifactViolation("earlier", "Earlier finding"));
        });
        scenario.Add(async token =>
        {
            calls++;
            await Task.Yield();
            cancellation.Cancel();
            if (when == "throw")
                token.ThrowIfCancellationRequested();

            return [new ArtifactViolation("later", "Later finding")];
        });
        if (when != "last")
        {
            scenario.Add(_ =>
            {
                calls++;
                return Findings();
            });
        }

        if (when == "before")
            cancellation.Cancel();

        Assert.CatchAsync<OperationCanceledException>(() => scenario.ValidateAsync(cancellation.Token));
        Assert.That(calls, Is.EqualTo(when == "before" ? 0 : 2));
        Assert.That(scenario.BlobRequests, Is.EqualTo(onManifest || when == "before" ? 0 : 1));
    }

    private static ValueTask<IReadOnlyList<ArtifactViolation>> Findings(params ArtifactViolation[] findings)
        => ValueTask.FromResult<IReadOnlyList<ArtifactViolation>>(findings);

    private sealed class ValidationScenario : IDisposable
    {
        private readonly bool onManifest;
        private readonly List<string> requests = [];
        private readonly HttpClient client;
        private readonly ArtifactFetcher fetcher;
        private readonly ArtifactInstaller installer;

        internal ValidationScenario(bool onManifest)
        {
            this.onManifest = onManifest;
            var archive = ZipTestData.Create(("item.txt", "payload"));
            var digest = ArtifactFetcherTest.Digest(archive);
            var manifest = CreateManifest(digest, archive.Length, ConnectorType, 2);
            var pin = ArtifactFetcherTest.Digest(manifest);
            client = CreateRegistry(manifest, pin, archive, digest, requests);
            var source = new ArtifactSource("oci", ArtifactSourceKind.Oci, "test", "1.0", digest,
                "registry.example/artifacts/test", pin);
            fetcher = new ArtifactFetcher(source, new OciRegistryClient(client));
            installer = new ArtifactInstaller(fetcher);
        }

        internal int BlobRequests => requests.Count(path => path.Contains("/blobs/", StringComparison.Ordinal));

        public void Dispose() => client.Dispose();

        internal void Add(Func<CancellationToken, ValueTask<IReadOnlyList<ArtifactViolation>>> check)
        {
            if (onManifest)
                fetcher.AddOciManifestValidation((_, token) => check(token));
            else
                installer.AddValidation((_, token) => check(token));
        }

        internal Task ValidateAsync(CancellationToken token = default) => installer.ValidateAsync(token);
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
        byte[] manifest, string manifestDigest, byte[] archive, string archiveDigest, List<string> requests, bool requireAuthentication = false)
        => new(new StubHttpHandler((request, _) =>
        {
            if (requireAuthentication && request.Headers.Authorization?.Scheme != "Basic")
            {
                var challenge = new HttpResponseMessage(HttpStatusCode.Unauthorized);
                challenge.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Basic", @"realm=""registry"""));
                return Task.FromResult(challenge);
            }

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
