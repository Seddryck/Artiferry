namespace Artiferry.Core.Testing;

public class ArtifactCleanTest
{
    [Test]
    public async Task Clean_RemovesAllAndCanBeRepeatedOnEmptyInventory()
    {
        using var root = new TestDirectory();
        var inventory = new InstallationInventory(Path.Combine(root.Path, "inventory.json"));
        var uninstaller = new ArtifactUninstaller(inventory);
        await uninstaller.CleanAsync();

        var first = await CreateInstallationAsync(inventory, root.Path, "first");
        var second = await CreateInstallationAsync(inventory, root.Path, "second");

        await uninstaller.CleanAsync();
        await uninstaller.CleanAsync();

        Assert.That(await inventory.ListAsync(), Is.Empty);
        Assert.That(Directory.Exists(first.Directory) || Directory.Exists(second.Directory), Is.False);
    }

    [Test]
    public async Task Clean_StopsAtFailureAndCanRetryRemainingReceipts()
    {
        using var root = new TestDirectory();
        var inventory = new InstallationInventory(Path.Combine(root.Path, "inventory.json"));
        var first = await CreateInstallationAsync(inventory, root.Path, "first");
        var blocked = new InstallationReceipt("example", "1.0", "local", Path.Combine(root.Path, "blocked"));
        await File.WriteAllTextAsync(blocked.Directory, "unexpected file");
        await inventory.RecordAsync(blocked);
        var last = await CreateInstallationAsync(inventory, root.Path, "last");
        var uninstaller = new ArtifactUninstaller(inventory);

        Assert.ThrowsAsync<IOException>(async () => await uninstaller.CleanAsync());
        Assert.That(await inventory.ListAsync(), Is.EqualTo(new[] { blocked, last }));
        Assert.That(Directory.Exists(first.Directory), Is.False);
        Assert.That(Directory.Exists(last.Directory), Is.True);

        File.Delete(blocked.Directory);
        await uninstaller.CleanAsync();

        Assert.That(await inventory.ListAsync(), Is.Empty);
        Assert.That(Directory.Exists(last.Directory), Is.False);
    }

    [Test]
    public async Task CleanSnapshot_StopsBetweenRemovalsAndLeavesNewReceipts()
    {
        using var root = new TestDirectory();
        using var cancellation = new CancellationTokenSource();
        var inventory = new InstallationInventory(Path.Combine(root.Path, "inventory.json"));
        var first = await CreateInstallationAsync(inventory, root.Path, "first");
        var second = await CreateInstallationAsync(inventory, root.Path, "second");
        var uninstaller = new ArtifactUninstaller(inventory);
        var snapshot = await inventory.ListAsync();

        Assert.CatchAsync<OperationCanceledException>(async () =>
            await ArtifactUninstaller.CleanSnapshotAsync(snapshot, async (receipt, token) =>
            {
                var removed = await uninstaller.UninstallAsync(receipt, token);
                await CreateInstallationAsync(inventory, root.Path, "added");
                cancellation.Cancel();
                return removed;
            }, cancellation.Token));

        Assert.That(await inventory.FindAsync(first.Directory), Is.Null);
        Assert.That(await inventory.FindAsync(second.Directory), Is.EqualTo(second));
        Assert.That(await inventory.FindAsync(Path.Combine(root.Path, "added")), Is.Not.Null);
    }

    private static async Task<InstallationReceipt> CreateInstallationAsync(InstallationInventory inventory, string root, string name)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        await File.WriteAllTextAsync(Path.Combine(directory, "artifact.txt"), name);
        var receipt = new InstallationReceipt(name, "1.0", "local", directory);
        await inventory.RecordAsync(receipt);
        return receipt;
    }
}
