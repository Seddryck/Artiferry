using System.Text.Json.Nodes;

namespace Artiferry.Core.Testing;

public class ArtifactInstallRequestTest
{
    [TestCase(null, false, "1.10")]
    [TestCase(null, true, "2.0")]
    [TestCase("1.9", false, "1.9")]
    [TestCase("3.0-rc.1", false, "3.0-rc.1")]
    [TestCase("2.0", true, "2.0")]
    public async Task Install_UsesCatalogDefaultSource(string? version, bool provideHostContext, string expectedVersion)
    {
        using var root = new TestDirectory();
        var catalog = await CreateCatalogAsync(root.Path);
        var destination = Path.Combine(root.Path, "installed");
        var hostContext = provideHostContext ? new ArtifactHostContext("net10.0", "win-x64", []) : null;
        var receipt = await catalog.Artifact("sales-schema", version, hostContext).InstallAsync(destination);

        Assert.That(receipt, Is.EqualTo(new InstallationReceipt("sales-schema", expectedVersion, "offline", destination)));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(destination, "version.txt")), Is.EqualTo(expectedVersion));
    }

    [Test]
    public async Task Install_UsesExplicitArchiveSourceForSelectedVersion()
    {
        using var root = new TestDirectory();
        var catalog = await CreateCatalogAsync(root.Path);
        var alternate = Directory.CreateDirectory(Path.Combine(root.Path, "other-archives")).FullName;
        const string archiveName = "sales-schema-1.10.zip";
        File.Copy(Path.Combine(root.Path, "archives", archiveName), Path.Combine(alternate, archiveName));
        var destination = Path.Combine(root.Path, "installed");
        Assert.ThrowsAsync<KeyNotFoundException>(
            () => catalog.Artifact("sales-schema").FromSource("unknown").InstallAsync(destination));

        var receipt = await catalog.Artifact("sales-schema").FromSource("other").InstallAsync(destination);

        Assert.That(receipt.Source, Is.EqualTo("other"));
        Assert.That(receipt.Version, Is.EqualTo("1.10"));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(destination, "version.txt")), Is.EqualTo("1.10"));
    }

    [Test]
    public async Task ValidateAndInstall_RunRegisteredPackageCheck()
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path,
            ("1.0", ZipTestData.Create(("manifest.json", "bad manifest"))));
        var inventory = await Inventory.OpenAsync(Path.Combine(root.Path, "inventory.json"));
        var destination = Path.Combine(root.Path, "installed");
        var violation = new ArtifactViolation("bad-manifest", "The manifest is invalid.", "manifest.json");
        var validations = 0;
        var request = catalog.Artifact("sales-schema").AddValidation(async (files, token) =>
        {
            validations++;
            var manifest = files.Single(file => file.Name == "manifest.json");
            using var reader = new StreamReader(manifest.OpenRead());
            return await reader.ReadToEndAsync(token) == "bad manifest" ? [violation] : [];
        });

        var preview = Assert.ThrowsAsync<ArtifactValidationException>(() => request.ValidateAsync());
        var install = Assert.ThrowsAsync<ArtifactValidationException>(() => request.InstallAsync(destination, inventory));

        Assert.That(preview!.Violations, Is.EqualTo(new[] { violation }));
        Assert.That(install!.Violations, Is.EqualTo(preview.Violations));
        Assert.That(validations, Is.EqualTo(2));
        Assert.That(Directory.Exists(destination), Is.False);
        Assert.That(await inventory.ListAsync(), Is.Empty);
    }

    [Test]
    public async Task Install_WithInventory_RecordsReceipt()
    {
        using var root = new TestDirectory();
        var catalog = await CreateCatalogAsync(root.Path);
        var inventoryPath = Path.Combine(root.Path, "inventory.json");
        var inventory = await Inventory.OpenAsync(inventoryPath);
        var destination = Path.Combine(root.Path, "installed");

        var receipt = await catalog.Artifact("sales-schema").InstallAsync(destination, inventory);

        var reopened = await Inventory.OpenAsync(inventoryPath);
        Assert.That(await reopened.FindAsync(destination), Is.EqualTo(receipt));
        Assert.That(receipt.Version, Is.EqualTo("1.10"));
    }

    [Test]
    public async Task Install_WithInventoryAndCanceledToken_LeavesInventoryEmpty()
    {
        using var root = new TestDirectory();
        var catalog = await CreateCatalogAsync(root.Path);
        var inventory = await Inventory.OpenAsync(Path.Combine(root.Path, "inventory.json"));
        var destination = Path.Combine(root.Path, "installed");
        var cancellationToken = new CancellationToken(canceled: true);

        var error = Assert.CatchAsync<OperationCanceledException>(
            () => catalog.Artifact("sales-schema").InstallAsync(destination, inventory, cancellationToken));

        Assert.That(error!.CancellationToken, Is.EqualTo(cancellationToken));
        Assert.That(await inventory.ListAsync(), Is.Empty);
        Assert.That(Directory.Exists(destination), Is.False);
    }

    [Test]
    public async Task Install_WithInventoryAndInvalidArchive_LeavesInventoryEmpty()
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", new byte[] { 1, 2, 3 }));
        var inventory = await Inventory.OpenAsync(Path.Combine(root.Path, "inventory.json"));
        var destination = Path.Combine(root.Path, "installed");

        Assert.ThrowsAsync<ArtifactArchiveException>(() => catalog.Artifact("sales-schema").InstallAsync(destination, inventory: inventory));

        Assert.That(await inventory.ListAsync(), Is.Empty);
        Assert.That(Directory.Exists(destination), Is.False);
    }

    [Test]
    public async Task Install_MissingOrIncompatibleExactVersion_LeavesDestinationAbsent()
    {
        using var root = new TestDirectory();
        var catalog = await CreateCatalogAsync(root.Path);
        var destination = Path.Combine(root.Path, "installed");

        Assert.ThrowsAsync<KeyNotFoundException>(() => catalog.Artifact("sales-schema", "9.0").InstallAsync(destination));
        var error = Assert.ThrowsAsync<ArtifactCompatibilityException>(
            () => catalog.Artifact("sales-schema", "2.0").InstallAsync(destination));

        Assert.That(error!.Compatibility.Diagnostics.Single().Code, Is.EqualTo(ArtifactCompatibilityDiagnosticCode.HostContextRequired));
        Assert.That(Directory.Exists(destination), Is.False);
    }

    [Test]
    public async Task Install_WithoutStableVersion_LeavesDestinationAbsent()
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path,
            ("2.0-rc.1", ZipTestData.Create(("candidate.txt", "candidate"))));
        var destination = Path.Combine(root.Path, "installed");

        Assert.ThrowsAsync<InvalidOperationException>(async () => await catalog.Artifact("sales-schema").InstallAsync(destination));
        Assert.That(Directory.Exists(destination), Is.False);
    }

    private static Task<Catalog> CreateCatalogAsync(string directory)
    {
        static OfflineTestCatalog.Entry Entry(string version, string requirements = "[]")
            => new(version, ZipTestData.Create(("version.txt", version)), JsonNode.Parse(requirements));

        return OfflineTestCatalog.CreateAsync(directory,
            [
                Entry("1.10"), Entry("1.9"), Entry("3.0-rc.1"),
                Entry("2.0", """[{"type":"dotnet-tfm","anyOf":["net10.0"]}]"""),
            ],
            document => document["sources"]!["other"] = JsonNode.Parse(
                """{"type":"file-zip","base":"./other-archives","template":"{id}-{version}.zip"}"""));
    }
}
