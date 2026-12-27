namespace Artiferry.Core.Testing;

public class InventoryWriteSessionTest
{
    [Test]
    public async Task Mutations_ReuseOneReadAndSaveOnlyCommittedChanges()
    {
        using var root = new TestDirectory();
        var inventory = new CountingInventory(Path.Combine(root.Path, "inventory.json"));
        var directory = Path.Combine(root.Path, "installed");
        var zip = ZipTestData.Create(("item.txt", "payload"));
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", zip), ("2.0", zip), ("3.0", zip));
        var receipt = await catalog.Artifact("sales-schema", "1.0").InstallAsync(directory, inventory);
        inventory.AssertCounts(1, 1);

        var updater = new ArtifactUpdater(catalog, inventory);
        var plan = await updater.PlanAsync(directory, "2.0");
        inventory.AssertCounts(1, 0);
        await updater.ApplyAsync(plan);
        inventory.AssertCounts(1, 1);
        Assert.ThrowsAsync<InvalidOperationException>(() => updater.ApplyAsync(plan));
        inventory.AssertCounts(1, 0);

        var request = inventory.Artifact("sales-schema");
        var current = await request.UpdateAsync(catalog, destinationDirectory: directory + Path.DirectorySeparatorChar);
        inventory.AssertCounts(1, 1);
        Assert.That(await request.UpdateAsync(catalog), Is.EqualTo(current));
        inventory.AssertCounts(1, 0);
        var noChange = await request.PlanAsync(catalog);
        inventory.AssertCounts(1, 0);
        Assert.That(await updater.ApplyAsync(noChange), Is.EqualTo(current));
        inventory.AssertCounts(0, 0);

        var uninstaller = new ArtifactUninstaller(inventory);
        Assert.ThrowsAsync<InvalidOperationException>(() => uninstaller.UninstallAsync(receipt));
        inventory.AssertCounts(1, 0);
        Assert.That(await request.UninstallAsync(), Is.True);
        inventory.AssertCounts(1, 1);
        Assert.That(await uninstaller.UninstallAsync(current), Is.False);
        inventory.AssertCounts(1, 0);

        await inventory.RecordAsync(current);
        inventory.AssertCounts(1, 1);
        Assert.That(await uninstaller.UninstallAsync(current), Is.True);
        inventory.AssertCounts(1, 1);
        await inventory.RecordAsync(current);
        inventory.AssertCounts(1, 1);
        Assert.That(await inventory.RemoveAsync(directory), Is.True);
        inventory.AssertCounts(1, 1);
        Assert.That(await inventory.RemoveAsync(directory), Is.False);
        inventory.AssertCounts(1, 0);
    }

    [Test]
    public async Task WaitingUninstall_ChecksTheLatestReceiptAndHonorsCancellation()
    {
        using var root = new TestDirectory();
        var path = Path.Combine(root.Path, "inventory.json");
        var inventory = new Inventory(path);
        var waiting = new CountingInventory(path);
        var directory = Directory.CreateDirectory(Path.Combine(root.Path, "installed")).FullName;
        var receipt = new InstallationReceipt("example", "1.0", "local", directory);
        await inventory.RecordAsync(receipt);
        var uninstaller = new ArtifactUninstaller(waiting);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var replacement = receipt with { Version = "2.0" };
        Task<bool> pending;
        await using (var session = await inventory.BeginWriteAsync(timeout.Token))
        {
            using var cancel = new CancellationTokenSource();
            var cancelled = uninstaller.UninstallAsync(receipt, cancel.Token);
            Assert.That(cancelled.IsCompleted, Is.False);
            cancel.Cancel();
            Assert.CatchAsync<OperationCanceledException>(() => cancelled);
            waiting.AssertCounts(0, 0);
            Assert.That(await inventory.FindAsync(directory), Is.EqualTo(receipt));
            Assert.That(Directory.Exists(directory), Is.True);

            pending = uninstaller.UninstallAsync(receipt, timeout.Token);
            Assert.That(pending.IsCompleted, Is.False);
            await session.RecordCommittedAsync(replacement);
        }

        Assert.ThrowsAsync<InvalidOperationException>(() => pending);
        waiting.AssertCounts(1, 0);
        Assert.That(await inventory.FindAsync(directory), Is.EqualTo(replacement));
        Assert.That(Directory.Exists(directory), Is.True);
        Assert.That(await uninstaller.UninstallAsync(replacement, timeout.Token), Is.True);
        waiting.AssertCounts(1, 1);
    }

    [Test]
    public async Task FailedUpdate_DoesNotSaveAndReleasesTheLock()
    {
        using var root = new TestDirectory();
        var path = Path.Combine(root.Path, "inventory.json");
        var directory = Directory.CreateDirectory(Path.Combine(root.Path, "installed")).FullName;
        var receipt = new InstallationReceipt("sales-schema", "1.0", "offline", directory);
        var inventory = new CountingInventory(path);
        await new Inventory(path).RecordAsync(receipt);
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("2.0", new byte[] { 1, 2, 3 }));
        Assert.ThrowsAsync<ArtifactArchiveException>(() => inventory.Artifact("sales-schema").UpdateAsync(catalog));
        inventory.AssertCounts(1, 0);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Assert.That(await new Inventory(path).RemoveAsync(directory, timeout.Token), Is.True);
        Assert.That(Directory.Exists(directory), Is.True);
    }

    [Test]
    public async Task Removal_CompletesItsSaveAfterDirectoryDeletionEvenWhenCancelled()
    {
        using var root = new TestDirectory();
        var path = Path.Combine(root.Path, "inventory.json");
        var directory = Directory.CreateDirectory(Path.Combine(root.Path, "installed")).FullName;
        var receipt = new InstallationReceipt("example", "1.0", "local", directory);
        var inventory = new Inventory(path);
        await inventory.RecordAsync(receipt);
        using var cancellation = new CancellationTokenSource();
        var counting = new CountingInventory(path, () =>
        {
            Assert.That(Directory.Exists(directory), Is.False);
            cancellation.Cancel();
        });

        Assert.That(await new ArtifactUninstaller(counting).UninstallAsync(receipt, cancellation.Token), Is.True);
        counting.AssertCounts(1, 1);
        Assert.That(cancellation.IsCancellationRequested, Is.True);
        Assert.That(await inventory.FindAsync(directory), Is.Null);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task FluentInstall_AfterPromotion_CommitsMetadataOrReturnsReceiptForRetry(bool writeFails)
    {
        using var root = new TestDirectory();
        using var cancellation = new CancellationTokenSource();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", ZipTestData.Create(("data.txt", "payload"))));
        var path = Path.Combine(root.Path, "inventory.json");
        var directory = Path.Combine(root.Path, "installed");
        var inventory = new CountingInventory(path, () =>
        {
            Assert.That(File.Exists(Path.Combine(directory, "data.txt")), Is.True);
            if (writeFails)
                throw new IOException("Unable to persist the inventory.");
            cancellation.Cancel();
        });
        var metadata = new InstallMetadata("approved");
        var request = catalog.Artifact("sales-schema").WithReceiptMetadata(metadata);
        var typed = new Inventory<InstallMetadata>(path);
        Task<InstallationReceipt> InstallAsync() => request.InstallAsync(directory, inventory, cancellation.Token);
        if (writeFails)
        {
            var failure = Assert.ThrowsAsync<InventoryUpdateException>(() => InstallAsync());
            Assert.That(failure!.InnerException, Is.TypeOf<IOException>());
            Assert.That(failure.Receipt.Metadata, Is.EqualTo(metadata));
            Assert.That(await typed.FindAsync(directory), Is.Null);
            await typed.RecordAsync(failure.Receipt);
        }
        else
        {
            var receipt = await InstallAsync();
            Assert.That(cancellation.IsCancellationRequested, Is.True);
            Assert.That(receipt.Metadata, Is.EqualTo(metadata));
        }

        inventory.AssertCounts(1, 1);
        Assert.That((await typed.FindAsync(directory))!.Metadata, Is.EqualTo(metadata));
    }

    private sealed record InstallMetadata(string Provenance) : IArtifactMetadata;

    private sealed class CountingInventory(string path, Action? beforeSave = null) : Inventory(path)
    {
        private int reads;
        private int saves;

        internal override Task<Dictionary<string, StoredReceipt>> ReadAsync(CancellationToken token)
        {
            reads++;
            return base.ReadAsync(token);
        }

        internal override Task SaveAsync(IEnumerable<StoredReceipt> receipts, CancellationToken token)
        {
            saves++;
            beforeSave?.Invoke();
            return base.SaveAsync(receipts, token);
        }

        internal void AssertCounts(int expectedReads, int expectedSaves)
        {
            Assert.That((reads, saves), Is.EqualTo((expectedReads, expectedSaves)));
            reads = saves = 0;
        }
    }
}
