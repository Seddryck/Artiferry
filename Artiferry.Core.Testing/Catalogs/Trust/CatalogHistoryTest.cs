using System.Security.Cryptography;

namespace Artiferry.Core.Testing;

public class CatalogHistoryTest
{
    [Test]
    public async Task Check_EnforcesFirstUseFloorWithoutCreatingOrAdvancingState()
    {
        using var root = new TestDirectory();
        using var key = RSA.Create(2048);
        var directory = Path.Combine(root.Path, "history");
        var history = new CatalogHistory("PROD", directory, minimumRevision: 7);
        var old = Claims(key, 6);
        Assert.ThrowsAsync<InvalidDataException>(() => history.CheckAsync(old));
        await history.CheckAsync(Claims(key, 23));
        Assert.That(Directory.Exists(directory), Is.False);
        Assert.ThrowsAsync<InvalidDataException>(() => history.AcceptAsync(old));
        Assert.ThrowsAsync<InvalidDataException>(() => history.AcceptAsync(Claims(key, 9, "test")));
        await history.AcceptAsync(Claims(key, 7));
        await history.CheckAsync(Claims(key, 7));
    }

    [Test]
    public async Task Check_RejectsAnInaccessiblePathInsteadOfAssumingFirstUse()
    {
        using var root = new TestDirectory();
        using var key = RSA.Create(2048);
        var blocked = Path.Combine(root.Path, "file");
        await File.WriteAllTextAsync(blocked, "keep");
        var history = new CatalogHistory("prod", Path.Combine(blocked, "history"));
        var claims = Claims(key, 1);
        Assert.ThrowsAsync(Is.InstanceOf<IOException>().Or.InstanceOf<UnauthorizedAccessException>(), () => history.CheckAsync(claims));
        Assert.ThrowsAsync(Is.InstanceOf<IOException>().Or.InstanceOf<UnauthorizedAccessException>(), () => history.AcceptAsync(claims));
        Assert.That(await File.ReadAllTextAsync(blocked), Is.EqualTo("keep"));
    }

    [Test]
    public async Task Accept_RejectsReplaysAndConflictsAfterRestartAndRotation()
    {
        using var root = new TestDirectory();
        using var key = RSA.Create(2048);
        using var next = RSA.Create(2048);
        var original = Claims(key, 3);
        await new CatalogHistory("prod", root.Path).AcceptAsync(original);
        var history = new CatalogHistory("Prod", root.Path);
        var path = Directory.GetFiles(root.Path, "*.json").Single();
        var state = await File.ReadAllBytesAsync(path);
        var repeated = Claims(key, 3);
        await history.AcceptAsync(repeated);
        Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(state));
        foreach (var rejected in new[] { Claims(next, 2), Claims(next, 3), Claims(key, 3, changed: true) })
        {
            Assert.ThrowsAsync<InvalidDataException>(() => history.CheckAsync(rejected));
            Assert.ThrowsAsync<InvalidDataException>(() => history.AcceptAsync(rejected));
        }

        await history.AcceptAsync(Claims(next, 4));
        Assert.ThrowsAsync<InvalidDataException>(() => history.AcceptAsync(original));
        await new CatalogHistory("test", root.Path).AcceptAsync(Claims(key, 1, "test"));
        var published = await new CatalogPublisher("prod", key, root.Path).SignAsync(ArtifactTestData.ExampleBytes());
        Assert.That(published.Revision, Is.EqualTo(1));
        Assert.ThrowsAsync<InvalidDataException>(() => history.AcceptAsync(original));
    }

    [Test]
    public async Task Accept_CompetingWritersCannotCommitConflictingPayloadsOrRollBack()
    {
        using var root = new TestDirectory();
        using var key = RSA.Create(2048);
        var first = new CatalogHistory("prod", root.Path);
        var second = new CatalogHistory("PROD", root.Path);
        var a = Claims(key, 5);
        var b = Claims(key, 5, changed: true);
        var older = Claims(key, 4);
        await first.CheckAsync(older);
        await first.CheckAsync(a);
        await second.CheckAsync(b);

        var attempts = new[] { first.AcceptAsync(a), second.AcceptAsync(b) };
        Assert.ThrowsAsync<InvalidDataException>(() => Task.WhenAll(attempts));
        Assert.That(attempts.Count(task => task.IsCompletedSuccessfully), Is.EqualTo(1));
        await first.CheckAsync(attempts[0].IsCompletedSuccessfully ? a : b);
        Assert.ThrowsAsync<InvalidDataException>(() => first.AcceptAsync(older));
    }

    [Test]
    public async Task Accept_RechecksExpiryAfterWaitingForLock()
    {
        using var root = new TestDirectory();
        using var key = RSA.Create(2048);
        var clock = new TestClock(DateTimeOffset.UnixEpoch);
        var expiry = clock.Now.AddTicks(1);
        var claims = Claims(key, 5, expiry: expiry);
        var history = new CatalogHistory("prod", root.Path, timeProvider: clock);
        await history.CheckAsync(claims);

        Task pending;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var store = new CatalogRevisionStore(root.Path, "prod", publisher: false);
        await using (await store.LockAsync(timeout.Token))
        {
            pending = history.AcceptAsync(claims, timeout.Token);
            Assert.That(pending.IsCompleted, Is.False);
            clock.Now = expiry;
        }

        Assert.ThrowsAsync<InvalidDataException>(() => pending);
        Assert.That(Directory.GetFiles(root.Path, "*.json"), Is.Empty);
        await history.AcceptAsync(Claims(key, 4));
    }

    [Test]
    public async Task Accept_StopsOnWriteFailureAndCorruption()
    {
        using var root = new TestDirectory();
        using var key = RSA.Create(2048);
        var history = new CatalogHistory("prod", root.Path);
        await history.AcceptAsync(Claims(key, 1));
        var next = Claims(key, 2);
        await history.CheckAsync(next);
        var path = Directory.GetFiles(root.Path, "*.json").Single();
        var state = await File.ReadAllBytesAsync(path);

        var lockPath = path + ".lock";
        File.Delete(lockPath);
        Directory.CreateDirectory(lockPath);
        Assert.ThrowsAsync(Is.InstanceOf<IOException>().Or.InstanceOf<UnauthorizedAccessException>(), () => history.AcceptAsync(next));
        Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(state));
        Directory.Delete(lockPath);
        if (OperatingSystem.IsWindows())
        {
            using var preventReplacement = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Assert.ThrowsAsync(Is.InstanceOf<IOException>().Or.InstanceOf<UnauthorizedAccessException>(), () => history.AcceptAsync(next));
            Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(state));
        }

        await File.WriteAllTextAsync(path, "{}");
        Assert.ThrowsAsync<InvalidDataException>(() => history.CheckAsync(next));
        Assert.ThrowsAsync<InvalidDataException>(() => history.AcceptAsync(next));
        Assert.That(await File.ReadAllTextAsync(path), Is.EqualTo("{}"));
    }

    private static VerifiedCatalogClaims Claims(RSA key, long revision, string source = "prod", bool changed = false,
        DateTimeOffset? expiry = null)
    {
        var bytes = ArtifactTestData.ExampleBytes();
        if (changed)
            bytes = [.. bytes, 10];
        var id = CatalogSignature.DeriveKeyId(key);
        var signature = CatalogSignature.Sign(bytes, id, key, source, revision, expiry);
        var keys = new Dictionary<string, RSA> { [id] = key };
        return CatalogSignature.Verify(bytes, signature, keys, source, timeProvider: new TestClock(DateTimeOffset.UnixEpoch)).Claims!;
    }
}
