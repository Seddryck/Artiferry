namespace Artiferry.Core.Testing;

public class InventoryTest
{
    [Test]
    public async Task Inventory_PersistsReplacesAndRemovesByDirectory()
    {
        using var root = new TestDirectory();
        var path = Path.Combine(root.Path, "installations.json");
        var location = Directory.CreateDirectory(Path.Combine(root.Path, "first")).FullName;
        var other = Path.Combine(root.Path, "second");
        await File.WriteAllTextAsync(Path.Combine(location, "installed.txt"), "payload");
        var initial = new InstallationReceipt("sales-schema", "1.0", "offline", location);
        var inventory = await Inventory.OpenAsync(path);
        Assert.That(File.Exists(path), Is.False);
        Assert.That(await inventory.ListAsync(), Is.Empty);
        Assert.That(await inventory.FindAsync(location), Is.Null);
        Assert.That(await inventory.RemoveAsync(location), Is.False);

        await inventory.RecordAsync(initial);
        await inventory.RecordAsync(initial with { Directory = other });
        await inventory.RecordAsync(initial with { Version = "1.1", Source = "releases" });
        var reopened = await Inventory.OpenAsync(path);

        Assert.That(await reopened.ListAsync(), Has.Count.EqualTo(2));
        Assert.That((await reopened.FindAsync(location + Path.DirectorySeparatorChar))!.Version, Is.EqualTo("1.1"));
        Assert.That((await reopened.FindAsync(other))!.Version, Is.EqualTo("1.0"));
        Assert.That(await reopened.RemoveAsync(location), Is.True);
        Assert.That(File.Exists(Path.Combine(location, "installed.txt")), Is.True);
        Assert.That(await reopened.FindAsync(location), Is.Null);
    }

    [Test]
    public async Task Inventory_MalformedDataAndBlockedWritesPreserveFile()
    {
        using var root = new TestDirectory();
        var path = Path.Combine(root.Path, "installations.json");
        var inventory = new Inventory(path);
        var receipt = new InstallationReceipt("sales-schema", "1.0", "offline", Path.Combine(root.Path, "installed"));

        await File.WriteAllTextAsync(path, "[{\"artifact\":\"sales-schema\"}]");
        Assert.ThrowsAsync<InvalidDataException>(() => Inventory.OpenAsync(path));
        Assert.ThrowsAsync<InvalidDataException>(async () => await inventory.RecordAsync(receipt));
        Assert.That(await File.ReadAllTextAsync(path), Is.EqualTo("[{\"artifact\":\"sales-schema\"}]"));

        if (OperatingSystem.IsWindows())
        {
            File.Delete(path);
            await inventory.RecordAsync(receipt);
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.ThrowsAsync(Is.InstanceOf<IOException>().Or.InstanceOf<UnauthorizedAccessException>(),
                    async () => await inventory.RecordAsync(receipt with { Version = "2.0" }));
            }

            Assert.That(await inventory.FindAsync(receipt.Directory), Is.EqualTo(receipt));
        }
    }

    [Test]
    public async Task Inventory_ConcurrentInstancesPreserveBothWrites()
    {
        using var root = new TestDirectory();
        var path = Path.Combine(root.Path, "installations.json");
        var first = new Inventory(path);
        var second = new Inventory(path);
        var receipt = new InstallationReceipt("sales-schema", "1.0", "offline", Path.Combine(root.Path, "first"));

        await Task.WhenAll(first.RecordAsync(receipt), second.RecordAsync(receipt with { Directory = Path.Combine(root.Path, "second") }));

        Assert.That(await first.ListAsync(), Has.Count.EqualTo(2));
    }
}
