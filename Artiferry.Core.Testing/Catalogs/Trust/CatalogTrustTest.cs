using System.Net;
using System.Security.Cryptography;

namespace Artiferry.Core.Testing;

public class CatalogTrustTest
{
    [Test]
    public async Task Open_PinnedAndUnsignedAreExplicitAndMutuallyExclusive()
    {
        var bytes = ArtifactTestData.ExampleBytes();
        var digest = ArtifactTestData.Digest(bytes);
        var pin = digest[7..].ToUpperInvariant();
        var source = CatalogSource.FromBytes(bytes);
        bytes[0] ^= 1;
        var reader = new CatalogReader();
        var policy = CatalogTrustPolicy.PinnedSha256("Stable", pin);
        var pinned = await reader.OpenAsync(source, policy);
        var unsigned = await reader.OpenAsync(source, CatalogTrustPolicy.Unsigned("Local"));

        Assert.That(pinned.Provenance, Is.EqualTo(new CatalogProvenance("stable", CatalogTrustMode.PinnedSha256, digest)));
        Assert.That(unsigned.Provenance, Is.EqualTo(new CatalogProvenance("local", CatalogTrustMode.Unsigned, digest)));
        Assert.That(pinned.Catalog.Artifacts, Has.Count.EqualTo(1));
        var error = Assert.ThrowsAsync<CatalogReadException>(() => reader.OpenAsync(CatalogSource.FromBytes(bytes), policy));
        Assert.That(error!.Inspection.DiagnosticCode, Is.EqualTo(CatalogDiagnosticCode.DigestMismatch));
        var conflicting = CatalogSource.FromBytes(bytes, new string('0', 64));
        Assert.ThrowsAsync<ArgumentException>(() => reader.OpenAsync(conflicting, policy));
        Assert.ThrowsAsync<ArgumentException>(() => reader.OpenAsync(conflicting, CatalogTrustPolicy.Unsigned("Stable")));
        Assert.Throws<ArgumentException>(() => CatalogTrustPolicy.PinnedSha256("Stable", "bad pin"));
    }

    [Test]
    public async Task Check_UsesOneHttpsSnapshotThroughAcceptanceAndReportsExactProvenance()
    {
        using var root = new TestDirectory();
        using var key = RSA.Create(2048);
        var bytes = ArtifactTestData.ExampleBytes();
        var expiresAt = DateTimeOffset.UtcNow.AddDays(1);
        var publication = await new CatalogPublisher("Stable", key, root.Path).SignAsync(bytes, expiresAt);
        var requests = new List<string>();
        using var client = new HttpClient(new StubHttpHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            requests.Add(path);
            var contents = path == "/catalog.sig" ? publication.Signature : bytes;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(contents) });
        }));
        var signature = CatalogSource.FromHttps(new Uri("https://example.test/catalog.sig?token=secret"));
        var source = CatalogSource.FromHttps(new Uri("https://example.test/catalog?token=secret"));
        var keys = new Dictionary<string, RSA> { [publication.KeyId] = key };
        var policy = CatalogTrustPolicy.Signed("STABLE", signature, keys, root.Path);
        keys.Clear();
        var candidate = await new CatalogReader(client).CheckAsync(source, policy);
        Assert.That(candidate.Catalog.GetArtifact("sales-schema", "1.0").Sources, Has.Count.EqualTo(2));
        Assert.That(Directory.GetFiles(root.Path, "consumer-*"), Is.Empty);
        var expected = new CatalogProvenance("stable", CatalogTrustMode.Signed, ArtifactTestData.Digest(bytes),
            publication.KeyId, ArtifactTestData.Digest(key.ExportSubjectPublicKeyInfo()), 1, expiresAt);
        bytes[0] ^= 1;
        var accepted = await candidate.AcceptAsync();

        Assert.That(accepted.Catalog, Is.SameAs(candidate.Catalog));
        Assert.That(accepted.Provenance, Is.EqualTo(expected));
        Assert.That(requests, Is.EqualTo(new[] { "/catalog", "/catalog.sig" }));
        Assert.That(Directory.GetFiles(root.Path, "consumer-*.json"), Has.Length.EqualTo(1));
    }

    [Test]
    public async Task Open_SeparatesPublisherFromArchiveSourceAndRoundTripsInstallationMetadata()
    {
        using var root = new TestDirectory();
        using var key = RSA.Create(2048);
        await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", ZipTestData.Create(("test.txt", "payload"))));
        var path = Path.Combine(root.Path, "catalog.json");
        var publication = await new CatalogPublisher("partners", key, root.Path, "release").SignAsync(await File.ReadAllBytesAsync(path));
        await File.WriteAllBytesAsync(path + ".sig", publication.Signature);
        var keys = new Dictionary<string, RSA> { ["release"] = key };
        var policy = CatalogTrustPolicy.Signed("partners", CatalogSource.FromFile(path + ".sig"), keys, root.Path);
        var snapshot = await new CatalogReader().OpenAsync(CatalogSource.FromFile(path), policy);
        var destination = Path.Combine(root.Path, "installed");
        var inventoryPath = Path.Combine(root.Path, "inventory.json");
        var inventory = new Inventory<CatalogProvenance>(inventoryPath);
        var receipt = await snapshot.Catalog.Artifact("sales-schema", "1.0").WithReceiptMetadata(snapshot.Provenance)
            .InstallAsync(destination, inventory);
        var reopened = await Inventory.OpenAsync<CatalogProvenance>(inventoryPath);

        Assert.That(snapshot.Catalog.DefaultSource, Is.EqualTo("offline"));
        Assert.That(snapshot.Provenance.SourceId, Is.EqualTo("partners"));
        Assert.That(snapshot.Provenance.KeyId, Is.EqualTo("release"));
        Assert.That(snapshot.Provenance.KeyFingerprint, Is.EqualTo(ArtifactTestData.Digest(key.ExportSubjectPublicKeyInfo())));
        Assert.That(receipt.Source, Is.Not.EqualTo("partners"));
        Assert.That((await reopened.FindAsync(destination))!.Metadata, Is.EqualTo(snapshot.Provenance));
    }

    [Test]
    public async Task Open_HandlesRotationAndRejectsOtherFeedsAndUntrustedKeys()
    {
        using var root = new TestDirectory();
        using var first = RSA.Create(2048);
        using var next = RSA.Create(2048);
        var bytes = ArtifactTestData.ExampleBytes();
        var source = CatalogSource.FromBytes(bytes);
        var firstId = CatalogSignature.DeriveKeyId(first);
        var nextId = CatalogSignature.DeriveKeyId(next);
        var keys = new Dictionary<string, RSA> { [firstId] = first, [nextId] = next };
        var reader = new CatalogReader();
        CatalogTrustPolicy Policy(RSA key, long revision, string sourceId = "prod")
        {
            var signature = CatalogSignature.Sign(bytes, CatalogSignature.DeriveKeyId(key), key, sourceId, revision);
            return CatalogTrustPolicy.Signed("prod", CatalogSource.FromBytes(signature), keys, root.Path);
        }

        await reader.OpenAsync(source, Policy(first, 1));
        var rotated = await reader.OpenAsync(source, Policy(next, 2));
        Assert.That(rotated.Provenance.KeyId, Is.EqualTo(nextId));
        Assert.That(rotated.Provenance.Revision, Is.EqualTo(2));
        Assert.ThrowsAsync<InvalidDataException>(() => reader.OpenAsync(source, Policy(first, 1)));
        var mismatch = Assert.ThrowsAsync<InvalidDataException>(() => reader.OpenAsync(source, Policy(next, 3, "other")));
        Assert.That(mismatch!.Message, Does.Contain("SourceMismatch"));
        keys.Remove(firstId);
        var unknown = Assert.ThrowsAsync<InvalidDataException>(() => reader.OpenAsync(source, Policy(first, 3)));
        Assert.That(unknown!.Message, Does.Contain("UnknownKey").And.Not.Contain(firstId));
        await reader.OpenAsync(source, Policy(next, 3));
    }

    [Test]
    public void Signed_RejectsConflictingConfigurationAndMismatchedFingerprint()
    {
        using var root = new TestDirectory();
        using var key = RSA.Create(2048);
        using var other = RSA.Create(2048);
        var signature = CatalogSource.FromBytes(new byte[1]);
        var keys = new Dictionary<string, RSA>();
        Assert.Throws<ArgumentException>(() => CatalogTrustPolicy.Signed("feed", signature, keys, root.Path));
        keys.Add(CatalogSignature.DeriveKeyId(key), other);
        Assert.Throws<ArgumentException>(() => CatalogTrustPolicy.Signed("feed", signature, keys, root.Path));
        keys[CatalogSignature.DeriveKeyId(key)] = key;
        var pinned = CatalogSource.FromBytes(ArtifactTestData.ExampleBytes(), new string('0', 64));
        Assert.Throws<ArgumentException>(() => CatalogTrustPolicy.Signed("feed", pinned, keys, root.Path));
        var policy = CatalogTrustPolicy.Signed("feed", signature, keys, root.Path);
        Assert.ThrowsAsync<ArgumentException>(() => new CatalogReader().OpenAsync(pinned, policy));
    }

    [Test]
    public void Open_MissingInvalidOrLegacySignatureNeverFallsBackOrExposesCredentials()
    {
        using var root = new TestDirectory();
        using var key = RSA.Create(2048);
        var keys = new Dictionary<string, RSA> { ["key"] = key };
        var bytes = ArtifactTestData.ExampleBytes();
        var source = CatalogSource.FromBytes(bytes);
        var uri = new Uri("https://user:password@example.test/feed.sig?token=secret");
        using var client = new HttpClient(new StubHttpHandler((_, _) => throw new HttpRequestException(uri.OriginalString)));
        var reader = new CatalogReader(client);
        var missing = CatalogTrustPolicy.Signed("prod", CatalogSource.FromHttps(uri), keys, root.Path);
        var error = Assert.ThrowsAsync<IOException>(() => reader.OpenAsync(source, missing));
        Assert.That(error!.ToString(), Does.Contain("signature").And.Contain("HttpFailure")
            .And.Not.Contain("password").And.Not.Contain("secret"));
        foreach (var signature in new[]
        {
            Array.Empty<byte>(),
            CatalogSignature.Sign(bytes, "key", key),
            CatalogSignature.Sign([.. bytes, 10], "key", key, "prod", 10),
        })
        {
            var policy = CatalogTrustPolicy.Signed("prod", CatalogSource.FromBytes(signature), keys, root.Path);
            Assert.ThrowsAsync<InvalidDataException>(() => reader.OpenAsync(source, policy));
        }

        Assert.That(Directory.GetFiles(root.Path), Is.Empty);
    }

    [Test]
    public async Task Check_InvalidCatalogAndHostRejectedCandidatesDoNotAdvanceHistory()
    {
        using var root = new TestDirectory();
        using var key = RSA.Create(2048);
        var reader = new CatalogReader();
        var keys = new Dictionary<string, RSA> { ["key"] = key };
        var bytes = ArtifactTestData.ExampleBytes();
        Task<CatalogCandidate> CheckAsync(string feed, byte[] input, long revision)
        {
            var signature = CatalogSignature.Sign(input, "key", key, feed, revision);
            var policy = CatalogTrustPolicy.Signed(feed, CatalogSource.FromBytes(signature), keys, root.Path, minimumRevision: 3);
            return reader.CheckAsync(CatalogSource.FromBytes(input), policy);
        }

        Assert.ThrowsAsync<InvalidDataException>(() => CheckAsync("a", bytes, 2));
        Assert.ThrowsAsync<CatalogReadException>(() => CheckAsync("a", "{"u8.ToArray(), 7));
        var a = await CheckAsync("a", bytes, 6);
        var b = await CheckAsync("b", bytes, 8);
        Assert.That(a.Catalog.Artifacts.Single().Artifact, Is.EqualTo(b.Catalog.Artifacts.Single().Artifact));
        Assert.That(Directory.GetFiles(root.Path), Is.Empty);
        var selected = await CheckAsync("a", bytes, 3);
        await selected.AcceptAsync();
        var newer = await CheckAsync("a", bytes, 9);
        await newer.AcceptAsync();
        Assert.ThrowsAsync<InvalidDataException>(() => a.AcceptAsync());
    }
}
