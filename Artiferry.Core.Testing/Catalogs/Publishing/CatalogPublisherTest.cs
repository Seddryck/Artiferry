using System.Security.Cryptography;

namespace Artiferry.Core.Testing;

public class CatalogPublisherTest
{
    [Test]
    public async Task Sign_ContinuesAfterRestartAndRotationAndSeparatesSources()
    {
        using var root = new TestDirectory();
        using var first = RSA.Create(2048);
        using var second = RSA.Create(2048);
        var bytes = ArtifactTestData.ExampleBytes();
        var later = DateTimeOffset.UtcNow.AddDays(1);
        var original = await new CatalogPublisher("Prod", first, root.Path).SignAsync(bytes, later);
        var rotated = await new CatalogPublisher("PROD", second, root.Path, "next").SignAsync(bytes, later.AddHours(-2));
        var independent = await new CatalogPublisher("test", second, root.Path).SignAsync(bytes);

        Assert.That(original.SourceId, Is.EqualTo("prod"));
        Assert.That(original.KeyId, Is.EqualTo(CatalogSignature.DeriveKeyId(first)));
        Assert.That(original.Revision, Is.EqualTo(1));
        Assert.That(rotated.Revision, Is.EqualTo(2));
        Assert.That(rotated.KeyId, Is.EqualTo("next"));
        Assert.That(independent.Revision, Is.EqualTo(1));
        Assert.That(independent.ExpiresAt, Is.Null);
        var keys = new Dictionary<string, RSA> { ["next"] = second };
        Assert.That(CatalogSignature.Verify(bytes, rotated.Signature, keys, "prod").Claims!.Revision, Is.EqualTo(2));
    }

    [Test]
    public async Task Sign_CompetingPublishersReserveUniqueRevisions()
    {
        using var root = new TestDirectory();
        using var first = RSA.Create(2048);
        using var second = RSA.Create(2048);
        var bytes = ArtifactTestData.ExampleBytes();
        var attempts = Enumerable.Range(0, 12).Select(i => new CatalogPublisher(i % 2 == 0 ? "Prod" : "prod",
            i % 2 == 0 ? first : second, root.Path).SignAsync(bytes));
        var results = await Task.WhenAll(attempts);

        Assert.That(results.Select(result => result.Revision), Is.EquivalentTo(Enumerable.Range(1, 12).Select(i => (long)i)));
    }

    [Test]
    public async Task Sign_PublicOnlyKeyFailureLeavesAGap()
    {
        using var root = new TestDirectory();
        using var key = RSA.Create(2048);
        using var publicKey = RSA.Create();
        publicKey.ImportParameters(key.ExportParameters(false));
        var bytes = ArtifactTestData.ExampleBytes();
        var failed = new CatalogPublisher("prod", publicKey, root.Path);
        Assert.CatchAsync<CryptographicException>(() => failed.SignAsync(bytes));

        var next = await new CatalogPublisher("prod", key, root.Path).SignAsync(bytes);
        Assert.That(next.Revision, Is.EqualTo(2));
    }

    [Test]
    public async Task Sign_StopsOnCorruptionOrOverflow()
    {
        using var root = new TestDirectory();
        using var key = RSA.Create(2048);
        var bytes = ArtifactTestData.ExampleBytes();
        var publisher = new CatalogPublisher("prod", key, root.Path);
        await publisher.SignAsync(bytes);
        var state = Directory.GetFiles(root.Path, "*.json").Single();
        var json = await File.ReadAllTextAsync(state);
        foreach (var corrupt in new[] { "{", "{}", json.Replace("prod", "test"), json.Replace("\"revision\":1", "\"revision\":9") })
        {
            await File.WriteAllTextAsync(state, corrupt);
            Assert.ThrowsAsync<InvalidDataException>(() => publisher.SignAsync(bytes));
            Assert.That(await File.ReadAllTextAsync(state), Is.EqualTo(corrupt));
        }

        var store = new CatalogRevisionStore(root.Path, "prod", publisher: true);
        await store.SaveAsync(long.MaxValue, null, CancellationToken.None);
        Assert.ThrowsAsync<OverflowException>(() => publisher.SignAsync(bytes));
        Assert.That((await store.ReadAsync(CancellationToken.None))!.Revision, Is.EqualTo(long.MaxValue));
    }
}
