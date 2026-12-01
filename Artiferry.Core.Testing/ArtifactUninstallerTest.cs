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

        var inventory = new InstallationInventory(Path.Combine(root.Path, "inventory.json"));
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
        var inventory = new InstallationInventory(Path.Combine(root.Path, "inventory.json"));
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
        var inventory = new InstallationInventory(Path.Combine(root.Path, "inventory.json"));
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
        var inventory = new InstallationInventory(Path.Combine(root.Path, "inventory.json"));
        var receipt = new InstallationReceipt("example", "1.0", "local", directory);
        await inventory.RecordAsync(receipt);

        using var handle = File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.ThrowsAsync(Is.InstanceOf<IOException>().Or.InstanceOf<UnauthorizedAccessException>(),
            async () => await new ArtifactUninstaller(inventory).UninstallAsync(receipt));
        Assert.That(await inventory.FindAsync(directory), Is.EqualTo(receipt));
    }
}
