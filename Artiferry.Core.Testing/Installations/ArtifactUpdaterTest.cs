namespace Artiferry.Core.Testing;

public class ArtifactUpdaterTest
{
    [Test]
    public async Task Update_PlansLatestOrExact_AndReplacesInventory()
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path,
            ("1.0", ZipTestData.Create(("old.txt", "old"))),
            ("1.9", ZipTestData.Create(("nine.txt", "nine"))),
            ("1.10", ZipTestData.Create(("new.txt", "new"))),
            ("2.0-rc.1", ZipTestData.Create(("candidate.txt", "candidate"))));
        var destination = Path.Combine(root.Path, "installed");
        var current = await new ArtifactInstaller(new ArtifactFetcher(catalog.GetArtifact("sales-schema", "1.0").GetSource()))
            .InstallAsync(destination);
        var inventory = new Inventory(Path.Combine(root.Path, "inventory.json"));
        await inventory.RecordAsync(current);
        var updater = new ArtifactUpdater(catalog, inventory, source =>
        {
            Assert.That(source.Version, Is.EqualTo("1.10"));
            return new ArtifactFetcher(source);
        });

        var exact = await updater.PlanAsync(destination, "2.0-rc.1");
        var latest = await updater.PlanAsync(destination, string.Empty);

        Assert.That(exact.Target!.Version, Is.EqualTo("2.0-rc.1"));
        Assert.That(latest.Current, Is.EqualTo(current));
        Assert.That(latest.Target!.Version, Is.EqualTo("1.10"));
        Assert.That((await updater.PlanAsync(destination, "1.0")).HasUpdate, Is.False);
        Assert.ThrowsAsync<KeyNotFoundException>(async () => await updater.PlanAsync(destination, "9.0"));
        Assert.ThrowsAsync<KeyNotFoundException>(async () => await updater.PlanAsync(Path.Combine(root.Path, "other")));

        var updated = await updater.ApplyAsync(latest);

        Assert.That(updated.Version, Is.EqualTo("1.10"));
        Assert.That(await inventory.FindAsync(destination), Is.EqualTo(updated));
        Assert.That(File.Exists(Path.Combine(destination, "old.txt")), Is.False);
        Assert.That(File.ReadAllText(Path.Combine(destination, "new.txt")), Is.EqualTo("new"));
        Assert.That((await updater.PlanAsync(destination)).HasUpdate, Is.False);
        Assert.ThrowsAsync<InvalidOperationException>(async () => await updater.ApplyAsync(latest));
    }

    [Test]
    public async Task FluentUpdate_MultipleInstalls_RequiresDestinationAndAppliesExactTarget()
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path,
            ("1.0", ZipTestData.Create(("old.txt", "old"))),
            ("1.1", ZipTestData.Create(("stable.txt", "stable"))),
            ("2.0-rc.1", ZipTestData.Create(("candidate.txt", "candidate"))));
        var inventory = await Inventory.OpenAsync(Path.Combine(root.Path, "inventory.json"));
        var firstDirectory = Path.Combine(root.Path, "first");
        var secondDirectory = Path.Combine(root.Path, "second");
        var request = catalog.Artifact("sales-schema", "1.0");
        var first = await request.InstallAsync(firstDirectory, inventory);
        var second = await request.InstallAsync(secondDirectory, inventory);

        Assert.ThrowsAsync<InvalidOperationException>(() => inventory.Artifact("sales-schema").PlanAsync(catalog));
        Assert.ThrowsAsync<InvalidOperationException>(() => inventory.Artifact("sales-schema").UpdateAsync(catalog));
        Assert.ThrowsAsync<KeyNotFoundException>(() => inventory.Artifact("sales-schema", "1.1")
            .UpdateAsync(catalog, destinationDirectory: firstDirectory));
        Assert.ThrowsAsync<KeyNotFoundException>(() => inventory.Artifact("sales-schema")
            .UpdateAsync(catalog, targetVersion: "9.0", destinationDirectory: firstDirectory));
        Assert.That(await inventory.ListAsync(), Is.EquivalentTo(new[] { first, second }));

        var artifact = inventory.Artifact("sales-schema", "1.0");
        var destination = firstDirectory + Path.DirectorySeparatorChar;
        var plan = await artifact.PlanAsync(catalog, targetVersion: "2.0-rc.1", destinationDirectory: destination);

        Assert.That(plan.Current, Is.EqualTo(first));
        Assert.That(plan.Target?.Version, Is.EqualTo("2.0-rc.1"));
        Assert.That(await inventory.ListAsync(), Is.EquivalentTo(new[] { first, second }));
        Assert.That(File.Exists(Path.Combine(firstDirectory, "old.txt")), Is.True);
        Assert.That(File.Exists(Path.Combine(firstDirectory, "candidate.txt")), Is.False);

        var updated = await artifact.UpdateAsync(catalog, targetVersion: "2.0-rc.1", destinationDirectory: destination);

        Assert.That(updated, Is.EqualTo(first with { Version = "2.0-rc.1" }));
        Assert.That(await inventory.ListAsync(), Is.EquivalentTo(new[] { updated, second }));
        Assert.That(File.Exists(Path.Combine(firstDirectory, "candidate.txt")), Is.True);
        Assert.That(File.Exists(Path.Combine(firstDirectory, "old.txt")), Is.False);
        Assert.That(File.Exists(Path.Combine(secondDirectory, "old.txt")), Is.True);
    }

    [Test]
    public async Task Update_FailedInstallPreservesReceipt()
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.1", new byte[] { 1, 2, 3 }));
        var destination = Directory.CreateDirectory(Path.Combine(root.Path, "installed")).FullName;
        await File.WriteAllTextAsync(Path.Combine(destination, "old.txt"), "old");
        var current = new InstallationReceipt("sales-schema", "1.0", "offline", destination);
        var inventory = new Inventory(Path.Combine(root.Path, "inventory.json"));
        await inventory.RecordAsync(current);
        var updater = new ArtifactUpdater(catalog, inventory);

        var plan = await updater.PlanAsync(destination);
        Assert.ThrowsAsync<ArtifactArchiveException>(async () => await updater.ApplyAsync(plan));

        Assert.That(await inventory.FindAsync(destination), Is.EqualTo(current));
        Assert.That(File.ReadAllText(Path.Combine(destination, "old.txt")), Is.EqualTo("old"));
    }

    [TestCase("sales-schema")]
    [TestCase("unlisted")]
    public async Task Update_NoNewerStableVersion_ReturnsNoUpdate(string artifact)
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path,
            ("1.0", ZipTestData.Create(("old.txt", "old"))),
            ("3.0-rc.1", ZipTestData.Create(("candidate.txt", "candidate"))));
        var destination = Path.Combine(root.Path, "installed");
        var receipt = new InstallationReceipt(artifact, "2.0", "offline", destination);
        var inventory = new Inventory(Path.Combine(root.Path, "inventory.json"));
        await inventory.RecordAsync(receipt);
        var updater = new ArtifactUpdater(catalog, inventory);

        var plan = await updater.PlanAsync(destination);

        Assert.That(plan.HasUpdate, Is.False);
        Assert.That(await updater.ApplyAsync(plan), Is.EqualTo(receipt));
    }

    [Test]
    [Platform("Win")]
    public async Task Update_InventoryWriteFailureIncludesInstalledReceipt()
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.1", ZipTestData.Create(("new.txt", "new"))));
        var destination = Directory.CreateDirectory(Path.Combine(root.Path, "installed")).FullName;
        var current = new InstallationReceipt("sales-schema", "1.0", "offline", destination);
        var path = Path.Combine(root.Path, "inventory.json");
        var inventory = new Inventory(path);
        await inventory.RecordAsync(current);
        var updater = new ArtifactUpdater(catalog, inventory);
        var plan = await updater.PlanAsync(destination);

        InventoryUpdateException? failure;
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            failure = Assert.ThrowsAsync<InventoryUpdateException>(async () => await updater.ApplyAsync(plan));

        Assert.That(failure!.Receipt.Version, Is.EqualTo("1.1"));
        Assert.That(await inventory.FindAsync(destination), Is.EqualTo(current));
        Assert.That(File.ReadAllText(Path.Combine(destination, "new.txt")), Is.EqualTo("new"));
        await inventory.RecordAsync(failure.Receipt);
        Assert.That(await inventory.FindAsync(destination), Is.EqualTo(failure.Receipt));
    }
}
