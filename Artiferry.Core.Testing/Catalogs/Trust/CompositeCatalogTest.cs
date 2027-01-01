using System.Security.Cryptography;
using System.Text;

namespace Artiferry.Core.Testing;

public class CompositeCatalogTest
{
    [Test]
    public async Task Composite_ListsFeedsAndInstallsFromTheOriginalDirectory()
    {
        using var root = new TestDirectory();
        await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", ZipTestData.Create(("data.txt", "payload"))),
            ("2.0", ZipTestData.Create(("data.txt", "latest"))));
        var local = new CatalogFeed(CatalogSource.FromFile(Path.Combine(root.Path, "catalog.json")), CatalogTrustPolicy.Unsigned("local"));
        var other = Encoding.UTF8.GetString(ArtifactTestData.ExampleBytes()).Replace("sales-schema", "other", StringComparison.Ordinal);
        var remote = new CatalogFeed(CatalogSource.FromBytes(Encoding.UTF8.GetBytes(other)), CatalogTrustPolicy.Unsigned("remote"));
        var catalog = await new CatalogReader().OpenCompositeAsync([local, remote]);

        Assert.That(catalog.Artifacts, Has.Count.EqualTo(3));
        Assert.That(catalog.GetPublisher("other").Provenance.SourceId, Is.EqualTo("remote"));
        var destination = Path.Combine(root.Path, "installed");
        var receipt = await catalog.Artifact("sales-schema").InstallAsync(destination);
        Assert.That(receipt.Version, Is.EqualTo("2.0"));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(destination, "data.txt")), Is.EqualTo("latest"));
    }

    [Test]
    public async Task Composite_ReportsOptionalFailuresAndRejectsRequiredFailures()
    {
        var source = CatalogSource.FromBytes(ArtifactTestData.ExampleBytes());
        var valid = new CatalogFeed(source, CatalogTrustPolicy.Unsigned("official"));
        var invalid = new CatalogFeed(source, CatalogTrustPolicy.PinnedSha256("private", new string('0', 64)));
        var reader = new CatalogReader();
        Assert.ThrowsAsync<CatalogReadException>(() => reader.OpenCompositeAsync([valid, invalid]));
        var catalog = await reader.OpenCompositeAsync([valid, invalid with { Optional = true }]);
        Assert.That(catalog.UnavailableSources, Is.EqualTo(new[] { "private" }));
        Assert.That(catalog.Artifacts, Has.Count.EqualTo(1));
        Assert.ThrowsAsync<ArgumentException>(() => reader.OpenCompositeAsync([valid, valid]));
        Assert.ThrowsAsync<OperationCanceledException>(() => reader.OpenCompositeAsync([valid], cancellationToken: new(true)));
    }

    [Test]
    public async Task Composite_RejectsConflictsAndHostErrorsBeforeAdvancingHistory()
    {
        using var root = new TestDirectory();
        using var key = RSA.Create(2048);
        var bytes = ArtifactTestData.ExampleBytes();
        var source = CatalogSource.FromBytes(bytes);
        var fallback = new CatalogFeed(source, CatalogTrustPolicy.Unsigned("fallback"));
        var reader = new CatalogReader();
        var feeds = new[] { Signed(2), fallback };
        Assert.ThrowsAsync<InvalidDataException>(() => reader.OpenCompositeAsync(feeds));
        Assert.ThrowsAsync<InvalidDataException>(() => reader.OpenCompositeAsync(feeds, (_, _) => "unknown"));
        Assert.ThrowsAsync<InvalidOperationException>(() => reader.OpenCompositeAsync(feeds, (_, _) => "stable",
            validate: _ => throw new InvalidOperationException("Alias conflict")));
        await reader.OpenCompositeAsync([Signed(1)]);

        var catalog = await reader.OpenCompositeAsync(feeds, (_, sources) => sources.Single(s => s.Revision == 2).SourceId);
        Assert.That(catalog.GetPublisher("sales-schema").Provenance.Revision, Is.EqualTo(2));
        Assert.ThrowsAsync<InvalidDataException>(() => reader.OpenCompositeAsync([Signed(1)]));

        CatalogFeed Signed(long revision)
        {
            var signature = CatalogSignature.Sign(bytes, "key", key, "stable", revision);
            return new(source, CatalogTrustPolicy.Signed("stable", CatalogSource.FromBytes(signature),
                new Dictionary<string, RSA> { ["key"] = key }, root.Path));
        }
    }
}
