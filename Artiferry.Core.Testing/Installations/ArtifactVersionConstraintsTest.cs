using System.Text.Json.Nodes;

namespace Artiferry.Core.Testing;

public class ArtifactVersionConstraintsTest
{
    [TestCase(UpdatePolicy.Pinned, null, null)]
    [TestCase(UpdatePolicy.Patch, null, "2.4.9")]
    [TestCase(UpdatePolicy.Minor, null, "2.9.0")]
    [TestCase(UpdatePolicy.Major, null, "3.2.0")]
    [TestCase(UpdatePolicy.Minor, "[2.4.0,2.9.0)", "2.4.9")]
    [TestCase(UpdatePolicy.Patch, "[2.5.0,3.0.0)", null)]
    [TestCase(UpdatePolicy.Major, "[2.9.0,3.0.0)", "2.9.0")]
    [TestCase(UpdatePolicy.Major, "(,2.4.1]", null)]
    public async Task PlanAndUpdate_IntersectRangeAndPolicyWithoutDownloadingDuringPlanning(
        UpdatePolicy policy, string? range, string? expected)
    {
        using var root = new TestDirectory();
        var catalog = await CreateCatalogAsync(root.Path);
        var path = Path.Combine(root.Path, "inventory.json");
        var inventory = new Inventory(path);
        var destination = Path.Combine(root.Path, "installed");
        var original = await catalog.Artifact("sales-schema", "2.4.1").InstallAsync(destination, inventory);
        var bytes = await File.ReadAllBytesAsync(path);
        var marker = Path.Combine(destination, "marker");
        await File.WriteAllTextAsync(marker, "original");
        var request = inventory.Artifact("sales-schema", "2.4.1").WithUpdatePolicy(policy);
        if (range is not null)
            request.WithVersionRange(range);
        var archives = Path.Combine(root.Path, "archives");
        var disconnected = Path.Combine(root.Path, "disconnected");
        Directory.Move(archives, disconnected);

        var plan = await request.PlanAsync(catalog);

        Assert.That(plan.Current, Is.EqualTo(original));
        Assert.That(plan.Target?.Version, Is.EqualTo(expected));
        Assert.That((await inventory.Artifact("sales-schema").PlanAsync(catalog)).Target!.Version, Is.EqualTo("3.2.0"));
        Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(bytes));
        if (expected is null)
        {
            var updater = new ArtifactUpdater(catalog, inventory, _ => throw new AssertionException("A no-op must not fetch."));
            Assert.That(await updater.ApplyAsync(plan), Is.EqualTo(original));
        }
        else
        {
            Directory.Move(disconnected, archives);
        }

        var updated = await request.UpdateAsync(catalog);

        Assert.That(updated.Version, Is.EqualTo(expected ?? original.Version));
        Assert.That(await inventory.FindAsync(destination), Is.EqualTo(updated));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(destination, "version.txt")), Is.EqualTo(updated.Version));
        if (expected is null)
        {
            Assert.That(await File.ReadAllTextAsync(marker), Is.EqualTo("original"));
            Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(bytes));
        }
    }

    [TestCase("[2.0.0,3.0.0)", "2.0.0")]
    [TestCase("(2.0.0,3.0.0]", "3.0.0")]
    [TestCase("[2.0.0]", "2.0.0")]
    [TestCase("(,2.0.0)", "1.9.9")]
    [TestCase("[2.0.0,)", "3.0.0")]
    public async Task Install_UsesNuGetIntervalBoundsAndKeepsRequestsIndependent(string range, string expected)
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path,
            ("1.9.9", Zip("1.9.9")), ("2.0.0", Zip("2.0.0")), ("3.0.0", Zip("3.0.0")), ("3.1.0-rc.1", Zip("3.1.0-rc.1")));
        var request = catalog.Artifact("sales-schema").WithVersionRange(range);

        var selected = await request.InstallAsync(Path.Combine(root.Path, "constrained"));
        var unrestricted = await catalog.Artifact("sales-schema").InstallAsync(Path.Combine(root.Path, "unrestricted"));

        Assert.That(selected.Version, Is.EqualTo(expected));
        Assert.That(unrestricted.Version, Is.EqualTo("3.0.0"));
    }

    [TestCase("net8.0", "2.4.9")]
    [TestCase("net10.0", "2.9.0")]
    public async Task Range_AppliesAlongsideHostCompatibilityForInstallAndUpdate(string framework, string expected)
    {
        using var root = new TestDirectory();
        var requirement = JsonNode.Parse("""[{"type":"dotnet-tfm","anyOf":["net10.0"]}]""");
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path,
        [
            new("2.4.9", Zip("2.4.9")),
            new("2.9.0", Zip("2.9.0"), requirement),
            new("2.9.1-rc.1", Zip("2.9.1-rc.1")),
            new("3.2.0", Zip("3.2.0")),
        ], configure: null);
        var host = new ArtifactHostContext(framework, "win-x64", []);
        var inventory = new Inventory(Path.Combine(root.Path, "inventory.json"));
        await inventory.RecordAsync(new("sales-schema", "1.0.0", "offline", Path.Combine(root.Path, "current")));
        const string range = "[2.0.0,3.0.0)";
        var request = inventory.Artifact("sales-schema", "1.0.0").WithVersionRange(range);

        var install = await catalog.Artifact("sales-schema", hostContext: host).WithVersionRange(range)
            .InstallAsync(Path.Combine(root.Path, "fresh"));
        var plan = await request.PlanAsync(catalog, hostContext: host);
        var update = await request.UpdateAsync(catalog, hostContext: host);

        Assert.That(install.Version, Is.EqualTo(expected));
        Assert.That(plan.Target!.Version, Is.EqualTo(expected));
        Assert.That(update.Version, Is.EqualTo(expected));
        Assert.That(plan.RejectedCandidates, Has.Count.EqualTo(framework == "net8.0" ? 1 : 0));
    }

    [TestCase("")]
    [TestCase("not a range")]
    [TestCase("[2.0,3.0")]
    [TestCase("[3.0,2.0]")]
    [TestCase("2.*")]
    public async Task MalformedOptions_FailWhenConfigured(string range)
    {
        using var root = new TestDirectory();
        var catalog = await CreateCatalogAsync(root.Path);
        var request = new Inventory(Path.Combine(root.Path, "inventory.json")).Artifact("sales-schema");
        Assert.Throws<ArgumentException>(() => catalog.Artifact("sales-schema").WithVersionRange(range));
        Assert.Throws<ArgumentException>(() => request.WithVersionRange(range));
        Assert.Throws<ArgumentOutOfRangeException>(() => request.WithUpdatePolicy((UpdatePolicy)99));
    }

    [TestCase(UpdatePolicy.Pinned, "2.4.9", "[2.0,4.0)")]
    [TestCase(UpdatePolicy.Patch, "2.9.0", "[2.0,4.0)")]
    [TestCase(UpdatePolicy.Minor, "3.2.0", "[2.0,4.0)")]
    [TestCase(UpdatePolicy.Major, "2.9.0", "(2.9.0,4.0)")]
    public async Task ExplicitUpdate_RejectsConflictsBeforeDownload(UpdatePolicy policy, string target, string range)
    {
        using var root = new TestDirectory();
        var catalog = await CreateCatalogAsync(root.Path);
        var inventory = new Inventory(Path.Combine(root.Path, "inventory.json"));
        var original = new InstallationReceipt("sales-schema", "2.4.1", "offline", Path.Combine(root.Path, "current"));
        await inventory.RecordAsync(original);
        var request = inventory.Artifact("sales-schema", "2.4.1").WithVersionRange(range).WithUpdatePolicy(policy);
        Directory.Move(Path.Combine(root.Path, "archives"), Path.Combine(root.Path, "disconnected"));

        var failure = Assert.ThrowsAsync<InvalidOperationException>(() => request.PlanAsync(catalog, target));
        Assert.That(failure!.Message, Does.Contain(target));
        Assert.ThrowsAsync<InvalidOperationException>(() => request.UpdateAsync(catalog, target));
        Assert.That(await inventory.FindAsync(original.Directory), Is.EqualTo(original));
        Assert.That(Directory.Exists(original.Directory), Is.False);
    }

    [Test]
    public async Task ExplicitPrerelease_RespectsRangeAndInstalledFilter()
    {
        using var root = new TestDirectory();
        var catalog = await CreateCatalogAsync(root.Path);
        const string target = "2.4.10-rc.1";
        const string range = "[2.4.10-rc.1,2.4.10)";
        var inventory = new Inventory(Path.Combine(root.Path, "inventory.json"));
        await inventory.RecordAsync(new("sales-schema", "2.4.1", "offline", Path.Combine(root.Path, "current")));
        var request = inventory.Artifact("sales-schema", "2.4.1").WithVersionRange(range).WithUpdatePolicy(UpdatePolicy.Patch);

        Assert.That((await request.PlanAsync(catalog)).HasUpdate, Is.False);
        Assert.That((await request.PlanAsync(catalog, target)).Target!.Version, Is.EqualTo(target));
        Assert.That((await request.UpdateAsync(catalog, target)).Version, Is.EqualTo(target));
        Assert.ThrowsAsync<KeyNotFoundException>(() => request.PlanAsync(catalog));
        var install = await catalog.Artifact("sales-schema", target).WithVersionRange(range).InstallAsync(Path.Combine(root.Path, "fresh"));
        Assert.That(install.Version, Is.EqualTo(target));
    }

    [Test]
    public async Task FreshInstall_NoMatchOrConflictingExactVersion_LeavesFilesAndInventoryUntouched()
    {
        using var root = new TestDirectory();
        var catalog = await CreateCatalogAsync(root.Path);
        Directory.Move(Path.Combine(root.Path, "archives"), Path.Combine(root.Path, "disconnected"));
        var destination = Path.Combine(root.Path, "installed");
        var path = Path.Combine(root.Path, "inventory.json");
        var inventory = new Inventory(path);
        var noMatch = catalog.Artifact("sales-schema").WithVersionRange("[4.0,5.0)");
        var exact = catalog.Artifact("sales-schema", "2.4.1").WithVersionRange("(2.4.1,3.0)");

        var error = Assert.ThrowsAsync<InvalidOperationException>(() => noMatch.InstallAsync(destination, inventory));
        Assert.That(error!.Message, Does.Contain("sales-schema").And.Contain("range"));
        Assert.ThrowsAsync<InvalidOperationException>(() => exact.ValidateAsync());
        Assert.ThrowsAsync<InvalidOperationException>(() => exact.InstallAsync(destination, inventory));
        Assert.That(Directory.Exists(destination) || File.Exists(path), Is.False);
    }

    private static Task<Catalog> CreateCatalogAsync(string directory)
        => OfflineTestCatalog.CreateAsync(directory,
            ("2.4.0", Zip("2.4.0")), ("2.4.1", Zip("2.4.1")), ("2.4.9", Zip("2.4.9")),
            ("2.4.10-rc.1", Zip("2.4.10-rc.1")), ("2.9.0", Zip("2.9.0")), ("3.2.0", Zip("3.2.0")));

    private static byte[] Zip(string version) => ZipTestData.Create(("version.txt", version));
}
