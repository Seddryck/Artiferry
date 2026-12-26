namespace Artiferry.Core.Testing;

public class ArtifactUninstallerTest
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task Uninstall_RemovesReceiptAndIsSafeToRepeat(bool directoryExists)
    {
        using var root = new TestDirectory();
        var directory = Path.Combine(root.Path, "installed");
        if (directoryExists)
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "artifact.txt"), "payload");
        }

        var inventory = new Inventory(Path.Combine(root.Path, "inventory.json"));
        var receipt = new InstallationReceipt("example", "1.0", "local", directory);
        await inventory.RecordAsync(receipt);
        var uninstaller = new ArtifactUninstaller(inventory);

        Assert.That(await uninstaller.UninstallAsync(receipt), Is.True);
        Assert.That(await inventory.FindAsync(directory), Is.Null);
        Assert.That(Directory.Exists(directory), Is.False);
        Assert.That(await uninstaller.UninstallAsync(receipt), Is.False);
    }

    [Test]
    public async Task Uninstall_StaleReceiptPreservesReplacement()
    {
        using var root = new TestDirectory();
        var directory = Directory.CreateDirectory(Path.Combine(root.Path, "installed")).FullName;
        var marker = Path.Combine(directory, "new.txt");
        await File.WriteAllTextAsync(marker, "replacement");
        var inventory = new Inventory(Path.Combine(root.Path, "inventory.json"));
        var receipt = new InstallationReceipt("example", "1.0", "local", directory);
        var replacement = receipt with { Version = "2.0" };
        await inventory.RecordAsync(replacement);

        Assert.ThrowsAsync<InvalidOperationException>(async () => await new ArtifactUninstaller(inventory).UninstallAsync(receipt));
        Assert.That(await inventory.FindAsync(directory), Is.EqualTo(replacement));
        Assert.That(await File.ReadAllTextAsync(marker), Is.EqualTo("replacement"));
    }

    [Test]
    public async Task Uninstall_FileAtDirectoryPathPreservesReceiptAndFile()
    {
        using var root = new TestDirectory();
        var directory = Path.Combine(root.Path, "installed");
        await File.WriteAllTextAsync(directory, "unexpected file");
        var inventory = new Inventory(Path.Combine(root.Path, "inventory.json"));
        var receipt = new InstallationReceipt("example", "1.0", "local", directory);
        await inventory.RecordAsync(receipt);

        Assert.ThrowsAsync<IOException>(async () => await new ArtifactUninstaller(inventory).UninstallAsync(receipt));
        Assert.That(await inventory.FindAsync(directory), Is.EqualTo(receipt));
        Assert.That(await File.ReadAllTextAsync(directory), Is.EqualTo("unexpected file"));
    }

    [Test]
    [Platform("Win")]
    public async Task Uninstall_BlockedFileRemovalPreservesReceipt()
    {
        using var root = new TestDirectory();
        var directory = Directory.CreateDirectory(Path.Combine(root.Path, "installed")).FullName;
        var marker = Path.Combine(directory, "locked.txt");
        await File.WriteAllTextAsync(marker, "locked");
        var inventory = new Inventory(Path.Combine(root.Path, "inventory.json"));
        var receipt = new InstallationReceipt("example", "1.0", "local", directory);
        await inventory.RecordAsync(receipt);

        using var handle = File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.ThrowsAsync(Is.InstanceOf<IOException>().Or.InstanceOf<UnauthorizedAccessException>(),
            async () => await new ArtifactUninstaller(inventory).UninstallAsync(receipt));
        Assert.That(await inventory.FindAsync(directory), Is.EqualTo(receipt));
    }

    [Test]
    public async Task UninstallMany_RemovesOnlySelectedReceipts()
    {
        using var root = new TestDirectory();
        var inventory = new Inventory(Path.Combine(root.Path, "inventory.json"));
        var older = Receipt(root.Path, "older", "1.0");
        var active = Receipt(root.Path, "active", "2.0");
        var unselected = Receipt(root.Path, "unselected", "3.0");
        Directory.CreateDirectory(active.Directory);
        Directory.CreateDirectory(unselected.Directory);
        await inventory.RecordAsync(active);
        await inventory.RecordAsync(unselected);
        await inventory.RecordAsync(older);

        var uninstaller = new ArtifactUninstaller(inventory);
        Assert.That(await uninstaller.UninstallManyAsync([older, active]), Is.True);

        Assert.That(await inventory.ListAsync(), Is.EqualTo(new[] { unselected }));
        Assert.That(Directory.Exists(active.Directory), Is.False);
        Assert.That(Directory.Exists(unselected.Directory), Is.True);
    }

    [TestCase("missing")]
    [TestCase("stale")]
    [TestCase("deletion-failure")]
    public async Task UninstallMany_UsesCallerOrderAndStopsAtFirstFailure(string scenario)
    {
        using var root = new TestDirectory();
        var inventory = new Inventory(Path.Combine(root.Path, "inventory.json"));
        var first = Receipt(root.Path, "z-older", "1.0");
        var failing = Receipt(root.Path, "m-middle", "2.0");
        var last = Receipt(root.Path, "a-active", "3.0");
        Directory.CreateDirectory(first.Directory);
        Directory.CreateDirectory(last.Directory);
        await inventory.RecordAsync(last);
        await inventory.RecordAsync(first);

        InstallationReceipt? current = null;
        if (scenario == "stale")
        {
            Directory.CreateDirectory(failing.Directory);
            current = failing with { Version = "2.1" };
            await inventory.RecordAsync(current);
        }
        else if (scenario == "deletion-failure")
        {
            await File.WriteAllTextAsync(failing.Directory, "unexpected file");
            current = failing;
            await inventory.RecordAsync(current);
        }

        var requestedLast = false;
        var uninstaller = new ArtifactUninstaller(inventory);
        if (scenario == "missing")
            Assert.That(await uninstaller.UninstallManyAsync(SelectedReceipts()), Is.False);
        else if (scenario == "stale")
            Assert.ThrowsAsync<InvalidOperationException>(async () => await uninstaller.UninstallManyAsync(SelectedReceipts()));
        else
            Assert.ThrowsAsync<IOException>(async () => await uninstaller.UninstallManyAsync(SelectedReceipts()));

        Assert.That(await inventory.FindAsync(first.Directory), Is.Null);
        Assert.That(Directory.Exists(first.Directory), Is.False);
        Assert.That(await inventory.FindAsync(failing.Directory), Is.EqualTo(current));
        Assert.That(Path.Exists(failing.Directory), Is.EqualTo(current is not null));
        Assert.That(requestedLast, Is.False);
        Assert.That(await inventory.FindAsync(last.Directory), Is.EqualTo(last));
        Assert.That(Directory.Exists(last.Directory), Is.True);

        IEnumerable<InstallationReceipt> SelectedReceipts()
        {
            yield return first;
            yield return failing;
            requestedLast = true;
            yield return last;
        }
    }

    [Test]
    public async Task FluentUninstall_ById_RemovesSingleInstallationAndReceipt()
    {
        using var root = new TestDirectory();
        var inventory = await Inventory.OpenAsync(Path.Combine(root.Path, "inventory.json"));
        var receipt = Receipt(root.Path, "installed", "1.0");
        Directory.CreateDirectory(receipt.Directory);
        await inventory.RecordAsync(receipt);

        Assert.That(await inventory.Artifact("example").UninstallAsync(), Is.True);
        Assert.That(Directory.Exists(receipt.Directory), Is.False);
        Assert.That(await inventory.ListAsync(), Is.Empty);
        Assert.That(await inventory.Artifact("example").UninstallAsync(), Is.False);
    }

    [Test]
    public async Task FluentUninstall_ByVersion_RemovesOnlyExactMatch()
    {
        using var root = new TestDirectory();
        var inventory = await Inventory.OpenAsync(Path.Combine(root.Path, "inventory.json"));
        var older = Receipt(root.Path, "older", "1.0");
        var newer = Receipt(root.Path, "newer", "2.0");
        Directory.CreateDirectory(older.Directory);
        Directory.CreateDirectory(newer.Directory);
        await inventory.RecordAsync(older);
        await inventory.RecordAsync(newer);

        Assert.That(await inventory.Artifact("example", "1.0").UninstallAsync(newer.Directory), Is.False);
        Assert.That(await inventory.Artifact("other", "2.0").UninstallAsync(newer.Directory), Is.False);
        Assert.That(await inventory.Artifact("example", "1.0").UninstallAsync(), Is.True);
        Assert.That(Directory.Exists(older.Directory), Is.False);
        Assert.That(Directory.Exists(newer.Directory), Is.True);
        Assert.That(await inventory.ListAsync(), Is.EqualTo(new[] { newer }));
    }

    [Test]
    public async Task FluentUninstall_MultipleMatchesRequireDestination()
    {
        using var root = new TestDirectory();
        var inventory = await Inventory.OpenAsync(Path.Combine(root.Path, "inventory.json"));
        var first = Receipt(root.Path, "first", "1.0");
        var second = Receipt(root.Path, "second", "1.0");
        Directory.CreateDirectory(first.Directory);
        Directory.CreateDirectory(second.Directory);
        await inventory.RecordAsync(first);
        await inventory.RecordAsync(second);

        Assert.ThrowsAsync<InvalidOperationException>(() => inventory.Artifact("example").UninstallAsync());
        Assert.ThrowsAsync<InvalidOperationException>(() => inventory.Artifact("example", "1.0").UninstallAsync());
        Assert.That(await inventory.ListAsync(), Is.EquivalentTo(new[] { first, second }));
        Assert.That(Directory.Exists(first.Directory), Is.True);
        Assert.That(Directory.Exists(second.Directory), Is.True);

        Assert.That(await inventory.Artifact("example", "1.0").UninstallAsync(first.Directory + Path.DirectorySeparatorChar), Is.True);
        Assert.That(Directory.Exists(first.Directory), Is.False);
        Assert.That(Directory.Exists(second.Directory), Is.True);
        Assert.That(await inventory.ListAsync(), Is.EqualTo(new[] { second }));
    }

    private static InstallationReceipt Receipt(string root, string directory, string version)
        => new("example", version, "local", Path.Combine(root, directory));
}
