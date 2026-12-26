using System.Text.Json.Nodes;

namespace Artiferry.Core.Testing;

public class SourceConfigurationTest
{
    [TestCase("offline", null, true, "offline")]
    [TestCase("offline", "other", true, "other")]
    [TestCase(null, null, false, "offline")]
    [TestCase(null, null, true, null)]
    [TestCase("offline", "missing", true, null)]
    [TestCase("offline", "registry", false, null)]
    public async Task Selection_AgreesAcrossOperations(string? defaultName, string? name, bool multiple, string? expected)
    {
        using var root = new TestDirectory();
        var zip = ZipTestData.Create(("data.txt", "payload"));
        await OfflineTestCatalog.CreateAsync(root.Path, ("2.0", zip));
        var path = Path.Combine(root.Path, "catalog.json");
        var document = JsonNode.Parse(await File.ReadAllBytesAsync(path))!;
        var sources = document["sources"]!;
        sources["registry"] = JsonNode.Parse("""{"type":"oci","base":"registry.example","template":"{id}@{manifestDigest}"}""");
        if (multiple)
            sources["other"] = new JsonObject { ["type"] = "file-zip", ["base"] = "./other", ["template"] = "{version}.zip" };
        if (defaultName is null)
            document.AsObject().Remove("defaultSource");
        else
            document["defaultSource"] = defaultName;
        await File.WriteAllTextAsync(path, document.ToJsonString());
        var catalog = await Catalog.OpenAsync(CatalogSource.FromFile(path));
        var inventory = new Inventory(Path.Combine(root.Path, "inventory.json"));
        await inventory.RecordAsync(new("sales-schema", "1.0", "offline", Path.Combine(root.Path, "current")));
        var install = catalog.Artifact("sales-schema");
        var update = inventory.Artifact("sales-schema");
        var output = Path.Combine(root.Path, "mirror");
        var mirror = catalog.Mirror().WriteTo(output);
        if (name is not null)
        {
            Assert.That(install.FromSource(name), Is.SameAs(install));
            Assert.That(update.FromSource(name), Is.SameAs(update));
            Assert.That(mirror.FromSource(name), Is.SameAs(mirror));
        }

        if (expected is null)
        {
            var error = name is null ? typeof(InvalidOperationException) : typeof(KeyNotFoundException);
            Assert.ThrowsAsync(Is.TypeOf(error), () => install.ValidateAsync());
            Assert.ThrowsAsync(Is.TypeOf(error), () => update.PlanAsync(catalog));
            Assert.ThrowsAsync<AggregateException>(() => mirror.CreateAsync());
            Assert.That(Directory.Exists(output), Is.False);
            return;
        }

        // Make only the selected source readable, including for the mirror.
        if (expected == "other")
        {
            Directory.CreateDirectory(Path.Combine(root.Path, "other"));
            File.Move(Path.Combine(root.Path, "archives", "sales-schema-2.0.zip"), Path.Combine(root.Path, "other", "2.0.zip"));
        }

        Assert.That((await update.PlanAsync(catalog)).Target!.Name, Is.EqualTo(expected));
        Assert.That((await update.UpdateAsync(catalog)).Source, Is.EqualTo(expected));
        Assert.That((await install.InstallAsync(Path.Combine(root.Path, "new"))).Source, Is.EqualTo(expected));
        Assert.That(File.Exists((await mirror.CreateAsync()).CatalogPath), Is.True);
    }

    [Test]
    public async Task InvalidOptions_FailBeforeFetchingAndRemainLocalToTheRequest()
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("2.0", ZipTestData.Create(("file", "content"))));
        var inventory = new Inventory(Path.Combine(root.Path, "inventory.json"));
        await inventory.RecordAsync(new("sales-schema", "1.0", "offline", Path.Combine(root.Path, "current")));
        var install = catalog.Artifact("sales-schema");
        var update = inventory.Artifact("sales-schema");
        var mirror = catalog.Mirror().WriteTo(Path.Combine(root.Path, "mirror"));
        Assert.Throws<ArgumentException>(() => install.FromSource(" "));
        Assert.Throws<ArgumentException>(() => update.FromSource(" "));
        Assert.Throws<ArgumentException>(() => mirror.FromSource(" "));
        Assert.Throws<ArgumentNullException>(() => install.WithOciRegistryClient(null!));
        Assert.Throws<ArgumentNullException>(() => update.WithOciRegistryClient(null!));
        Assert.Throws<ArgumentNullException>(() => mirror.WithOciRegistryClient(null!));
        Assert.Throws<ArgumentNullException>(() => install.AddOciManifestValidation(null!));
        Assert.Throws<ArgumentNullException>(() => update.AddOciManifestValidation(null!));

        await install.ValidateAsync();
        Assert.That(install.AddOciManifestValidation(_ => true, "check", "Check"), Is.SameAs(install));
        Assert.That(update.AddOciManifestValidation(_ => true, "check", "Check"), Is.SameAs(update));
        Assert.ThrowsAsync<InvalidOperationException>(() => install.ValidateAsync());
        Assert.ThrowsAsync<InvalidOperationException>(() => update.PlanAsync(catalog));
        var client = new OciRegistryClient();
        Assert.That(install.WithOciRegistryClient(client), Is.SameAs(install));
        Assert.That(update.WithOciRegistryClient(client), Is.SameAs(update));
        Assert.That(mirror.WithOciRegistryClient(client), Is.SameAs(mirror));
        Assert.ThrowsAsync<ArgumentException>(() => install.ValidateAsync());
        Assert.ThrowsAsync<ArgumentException>(() => update.PlanAsync(catalog));
        Assert.ThrowsAsync<ArgumentException>(() => mirror.CreateAsync());
        await catalog.Artifact("sales-schema").ValidateAsync();
    }

    [Test]
    public async Task Plan_KeepsHttpsBindingWhenTheRequestIsReused()
    {
        using var root = new TestDirectory();
        var zip = ZipTestData.Create(("item.txt", "payload"));
        var json = JsonNode.Parse(CatalogDocumentTest.ExampleBytes())!;
        json["artifacts"]![0]!["digests"]!["archive"] = ArtifactFetcherTest.Digest(zip);
        var catalog = await new CatalogReader().ReadAsync(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(json));
        var inventory = new Inventory(Path.Combine(root.Path, "inventory.json"));
        await inventory.RecordAsync(new("sales-schema", "0.9", "offline", Path.Combine(root.Path, "current")));
        var request = inventory.Artifact("sales-schema");
        var plan = await request.FromSource("releases").PlanAsync(catalog);
        var other = await request.FromSource("oci").PlanAsync(catalog);
        Assert.That(other.Target!.Kind, Is.EqualTo(ArtifactSourceKind.Oci));

        var requests = new List<string>();
        using var client = new HttpClient(new StubHttpHandler((message, _) =>
        {
            requests.Add(message.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(zip) });
        }));
        var updater = new ArtifactUpdater(catalog, inventory, source => new ArtifactFetcher(source, client));
        var receipt = await updater.ApplyAsync(plan);
        Assert.That(receipt.Source, Is.EqualTo("releases"));
        Assert.That(requests, Is.EqualTo(new[] { "https://releases.example/sales-schema-1.0.zip" }));
    }

    [Test]
    public async Task CustomFactory_ReceivesThePlannedSourceAndCannotSubstituteAnother()
    {
        using var root = new TestDirectory();
        var zip = ZipTestData.Create(("file", "payload"));
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", zip), ("2.0", zip));
        var inventory = new Inventory(Path.Combine(root.Path, "inventory.json"));
        var receipt = new InstallationReceipt("sales-schema", "1.0", "offline", Path.Combine(root.Path, "current"));
        await inventory.RecordAsync(receipt);
        var plan = await inventory.Artifact("sales-schema").FromSource("offline").PlanAsync(catalog);
        ArtifactFetcher Wrong(ArtifactSource source) => new(catalog.GetArtifact("sales-schema", "1.0").GetSource());
        var updater = new ArtifactUpdater(catalog, inventory, Wrong);
        Assert.ThrowsAsync<InvalidOperationException>(() => updater.ApplyAsync(plan));
        var mirror = new ArtifactMirror(catalog, Wrong);
        var output = MirrorTarget.Offline(Path.Combine(root.Path, "mirror"));
        Assert.ThrowsAsync<InvalidOperationException>(() => mirror.CreateAsync(output, [new("sales-schema", "2.0")]));
        Assert.That(Directory.Exists(output.Directory), Is.False);
        Assert.That(await inventory.FindAsync(receipt.Directory), Is.EqualTo(receipt));
        var calls = 0;
        var applying = new ArtifactUpdater(catalog, inventory, source =>
        {
            calls++;
            Assert.That(source, Is.SameAs(plan.Target));
            return new ArtifactFetcher(source);
        });
        await applying.ApplyAsync(plan);
        Assert.That(calls, Is.EqualTo(1));
    }
}
