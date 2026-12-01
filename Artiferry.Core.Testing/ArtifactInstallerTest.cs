namespace Artiferry.Core.Testing;

public class ArtifactInstallerTest
{
    [Test]
    public async Task Install_CreatesParentsAndReturnsReceipt_AndExplicitlyReplaces()
    {
        using var root = new TestDirectory();
        var destination = Path.Combine(root.Path, "parent", "installed");
        var fetcher = await ZipTestData.CreateFetcherAsync(Path.Combine(root.Path, "first.zip"), ZipTestData.Create(("old.txt", "old")));

        var receipt = await new ArtifactInstaller(fetcher).InstallAsync(destination);

        Assert.That(receipt, Is.EqualTo(new InstallationReceipt("sales-schema", "1.0", "offline", destination)));
        Assert.That(File.ReadAllText(Path.Combine(destination, "old.txt")), Is.EqualTo("old"));
        var newer = await ZipTestData.CreateFetcherAsync(Path.Combine(root.Path, "next.zip"), ZipTestData.Create(("nested/new.txt", "next")), "1.1");

        Assert.ThrowsAsync<IOException>(async () => await new ArtifactInstaller(newer).InstallAsync(destination));
        var updated = await new ArtifactInstaller(newer).InstallAsync(destination, replaceExisting: true);

        Assert.That(updated.Version, Is.EqualTo("1.1"));
        Assert.That(File.Exists(Path.Combine(destination, "old.txt")), Is.False);
        Assert.That(File.ReadAllText(Path.Combine(destination, "nested", "new.txt")), Is.EqualTo("next"));
        Assert.That(Directory.GetDirectories(Path.GetDirectoryName(destination)!), Is.EqualTo(new[] { destination }));
    }

    [TestCase("invalid")]
    [TestCase("traversal")]
    [TestCase("conflict")]
    [TestCase("cancelled")]
    [TestCase("digest")]
    public async Task Install_FailuresPreserveOldInstallation(string failure)
    {
        using var root = new TestDirectory();
        var destination = Directory.CreateDirectory(Path.Combine(root.Path, "installed")).FullName;
        await File.WriteAllTextAsync(Path.Combine(destination, "old.txt"), "old");
        var bytes = failure switch
        {
            "invalid" => new byte[] { 1, 2, 3 },
            "traversal" => ZipTestData.Create(("../escaped.txt", "bad")),
            "conflict" => ZipTestData.Create(("x", "one"), ("x/y", "two")),
            _ => ZipTestData.Create(("new.txt", "new")),
        };
        var archive = Path.Combine(root.Path, "archive.zip");
        var fetcher = await ZipTestData.CreateFetcherAsync(archive, bytes);
        using var cancellation = new CancellationTokenSource();
        if (failure == "cancelled")
            cancellation.Cancel();
        if (failure == "digest")
            await File.WriteAllBytesAsync(archive, [0]);

        var installer = new ArtifactInstaller(fetcher);
        if (failure == "cancelled")
        {
            Assert.CatchAsync<OperationCanceledException>(async () => await installer.InstallAsync(destination, true, cancellation.Token));
        }
        else
        {
            Assert.ThrowsAsync<ArtifactArchiveException>(async () => await installer.InstallAsync(destination, true, cancellation.Token));
        }

        Assert.That(File.ReadAllText(Path.Combine(destination, "old.txt")), Is.EqualTo("old"));
        Assert.That(File.Exists(Path.Combine(root.Path, "escaped.txt")), Is.False);
        Assert.That(Directory.GetDirectories(root.Path), Is.EqualTo(new[] { destination }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Promote_PromotionFailure_RestoresOrPreservesBackup(bool rollbackFails)
    {
        using var root = new TestDirectory();
        var destination = Directory.CreateDirectory(Path.Combine(root.Path, "installed")).FullName;
        File.WriteAllText(Path.Combine(destination, "old.txt"), "old");
        using var stage = new StagedDirectory(destination);

        Assert.Throws<IOException>(() => stage.Promote(true, (from, to) =>
        {
            if (from == stage.StagingPath || (rollbackFails && to == destination))
                throw new IOException("Injected move failure.");
            Directory.Move(from, to);
        }));

        var oldDirectory = rollbackFails
            ? Directory.GetDirectories(root.Path, "artiferry-backup-*").Single()
            : destination;
        Assert.That(File.ReadAllText(Path.Combine(oldDirectory, "old.txt")), Is.EqualTo("old"));
    }
}
