using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Artiferry.Core.Testing;

public class InstallationMetadataTest
{
    [Test]
    public async Task Install_RecordsTypedMetadataAndReadsLegacyReceipts()
    {
        using var root = new TestDirectory();
        var path = Path.Combine(root.Path, "inventory.json");
        var legacy = new InstallationReceipt("legacy", "1.0", "local", Path.Combine(root.Path, "legacy"));
        await new Inventory(path).RecordAsync(legacy);
        var inventory = await Inventory<HostMetadata>.OpenAsync(path);
        var fetcher = await ZipTestData.CreateFetcherAsync(Path.Combine(root.Path, "archive.zip"), ZipTestData.Create(("a.txt", "payload")));
        var installer = new ArtifactInstaller(fetcher, inventory);
        var destination = Path.Combine(root.Path, "installed");
        var metadata = new HostMetadata(Active: true);

        var receipt = await installer.InstallAsync(destination, metadata: metadata);
        Inventory<HostMetadata> reopened = await Inventory.OpenAsync<HostMetadata>(path);

        Assert.That(receipt.Metadata, Is.EqualTo(metadata));
        Assert.That(await reopened.FindAsync(destination), Is.EqualTo(receipt));
        Assert.That(await reopened.FindAsync(legacy.Directory), Is.EqualTo(legacy));
        var json = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsArray();
        Assert.That(json[0]!.AsObject().ContainsKey("metadata"), Is.False);
        Assert.That(json[1]!["metadata"]!["active"]!.GetValue<bool>(), Is.True);

        var replacement = await installer.InstallAsync(destination, replaceExisting: true);
        Assert.That(replacement.Metadata, Is.EqualTo(metadata));
        var plain = await installer.InstallAsync(Path.Combine(root.Path, "plain"));
        Assert.That(await reopened.FindAsync(plain.Directory), Is.EqualTo(plain));
        Assert.That(plain.Metadata, Is.Null);

        var untracked = await new ArtifactInstaller(fetcher).InstallAsync(Path.Combine(root.Path, "untracked"), metadata);
        Assert.That(untracked.Metadata, Is.EqualTo(metadata));
        Assert.That(await reopened.FindAsync(untracked.Directory), Is.Null);
    }

    [Test]
    public async Task Inventory_OperationsPreserveUnrelatedMetadataFields()
    {
        using var root = new TestDirectory();
        var path = Path.Combine(root.Path, "inventory.json");
        var typed = new Inventory<HostMetadata>(path);
        var untyped = new Inventory(path);
        var tracked = new InstallationReceipt("example", "1.0", "local", Path.Combine(root.Path, "tracked"))
        {
            Metadata = new HostMetadata(true),
        };
        var other = tracked with { Directory = Path.Combine(root.Path, "other"), Metadata = null };
        await typed.RecordAsync(tracked);
        var json = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
        json[0]!["metadata"]!["extra"] = "newer application field";
        await File.WriteAllTextAsync(path, json.ToJsonString());

        await typed.RecordAsync(other);
        Assert.That(await untyped.RemoveAsync(other.Directory), Is.True);

        Assert.That((await typed.FindAsync(tracked.Directory))!.Metadata, Is.EqualTo(new HostMetadata(true)));
        var reread = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
        Assert.That(reread[0]!["metadata"]!["extra"]!.GetValue<string>(), Is.EqualTo("newer application field"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Install_LeavesInventoryUntouchedWhenValidationFailsOrCancels(bool cancel)
    {
        using var root = new TestDirectory();
        using var cancellation = new CancellationTokenSource();
        var path = Path.Combine(root.Path, "inventory.json");
        var inventory = await Inventory<HostMetadata>.OpenAsync(path);
        var fetcher = await ZipTestData.CreateFetcherAsync(Path.Combine(root.Path, "archive.zip"), ZipTestData.Create(("a.txt", "payload")));
        var destination = Path.Combine(root.Path, "installed");
        var original = new InstallationReceipt(fetcher.Source.Artifact, "0.9", "local", destination)
        {
            Metadata = new HostMetadata(true),
        };
        await inventory.RecordAsync(original);
        var bytes = await File.ReadAllBytesAsync(path);
        var installer = new ArtifactInstaller(fetcher, inventory).AddValidation((_, token) =>
        {
            if (cancel)
                cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyList<ArtifactViolation>>([new("rejected", "Rejected.")]);
        });

        if (cancel)
        {
            Assert.CatchAsync<OperationCanceledException>(async () =>
                await installer.InstallAsync(destination, new HostMetadata(), true, cancellation.Token));
        }
        else
        {
            Assert.ThrowsAsync<ArtifactValidationException>(async () =>
                await installer.InstallAsync(destination, new HostMetadata(), true, cancellation.Token));
        }

        Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(bytes));
        Assert.That(Directory.Exists(destination), Is.False);
    }

    [Test]
    public async Task Install_RecordsReceiptEvenIfCancellationOccursAfterPromotion()
    {
        using var root = new TestDirectory();
        using var cancellation = new CancellationTokenSource();
        var path = Path.Combine(root.Path, "inventory.json");
        var destination = Path.Combine(root.Path, "installed");
        var inventory = new Inventory<CommitMetadata>(path);
        var fetcher = await ZipTestData.CreateFetcherAsync(Path.Combine(root.Path, "archive.zip"), ZipTestData.Create(("a.txt", "payload")));
        var metadata = new CommitMetadata { OnSerialize = () =>
        {
            Assert.That(File.Exists(Path.Combine(destination, "a.txt")), Is.True);
            cancellation.Cancel();
        } };

        await new ArtifactInstaller(fetcher, inventory).InstallAsync(destination, metadata, cancellationToken: cancellation.Token);

        Assert.That(cancellation.IsCancellationRequested, Is.True);
        Assert.That((await inventory.FindAsync(destination))!.Metadata, Is.TypeOf<CommitMetadata>());
    }

    [Test]
    [Platform("Win")]
    public async Task Install_InventoryWriteFailureCarriesMetadataForRetry()
    {
        using var root = new TestDirectory();
        var path = Path.Combine(root.Path, "inventory.json");
        var inventory = new Inventory<HostMetadata>(path);
        var destination = Path.Combine(root.Path, "installed");
        var previous = new InstallationReceipt("old", "1.0", "local", destination);
        await inventory.RecordAsync(previous);
        var fetcher = await ZipTestData.CreateFetcherAsync(Path.Combine(root.Path, "archive.zip"), ZipTestData.Create(("a.txt", "payload")));
        var metadata = new HostMetadata(true);
        var installer = new ArtifactInstaller(fetcher, inventory);

        InventoryUpdateException? error;
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            error = Assert.ThrowsAsync<InventoryUpdateException>(async () =>
                await installer.InstallAsync(destination, metadata));
        }

        Assert.That(error!.Receipt.Metadata, Is.EqualTo(metadata));
        Assert.That(File.Exists(Path.Combine(destination, "a.txt")), Is.True);
        Assert.That(await inventory.FindAsync(destination), Is.EqualTo(previous));
        await inventory.RecordAsync(error.Receipt);
        Assert.That(await inventory.FindAsync(destination), Is.EqualTo(error.Receipt));
    }

    [Test]
    public async Task UpdateAndUninstall_HandleApplicationMetadataChangesWithoutLosingState()
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.1", ZipTestData.Create(("next.txt", "next"))));
        var inventory = new Inventory<HostMetadata>(Path.Combine(root.Path, "inventory.json"));
        var directory = Directory.CreateDirectory(Path.Combine(root.Path, "installed")).FullName;
        await inventory.RecordAsync(new("sales-schema", "1.0", "offline", directory) { Metadata = new HostMetadata() });
        var updater = new ArtifactUpdater(catalog, inventory);
        var plan = await updater.PlanAsync(directory);
        await inventory.RecordAsync(plan.Current with { Metadata = new HostMetadata(true) });

        var receipt = await updater.ApplyAsync(plan);

        Assert.That(receipt.Metadata, Is.EqualTo(new HostMetadata(true)));
        Assert.That(await inventory.FindAsync(directory), Is.EqualTo(receipt));
        Assert.That(await new ArtifactUninstaller(new Inventory(Path.Combine(root.Path, "inventory.json")))
            .UninstallAsync(receipt), Is.True);
        Assert.That(Directory.Exists(directory), Is.False);
    }

    [Test]
    public async Task Update_ReplacesProvenanceOnlyWhenTheVersionChanges()
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.1", ZipTestData.Create(("next.txt", "next"))));
        var path = Path.Combine(root.Path, "inventory.json");
        var inventory = new Inventory<CatalogProvenance>(path);
        var directory = Directory.CreateDirectory(Path.Combine(root.Path, "installed")).FullName;
        var original = new CatalogProvenance("partners", CatalogTrustMode.Signed, new string('a', 64), Revision: 1);
        var next = original with { CatalogDigest = new string('b', 64), Revision = 2 };
        await inventory.RecordAsync(new("sales-schema", "1.0", "offline", directory) { Metadata = original });

        var receipt = await inventory.Artifact("sales-schema").WithReceiptMetadata(next).UpdateAsync(catalog);

        Assert.That(receipt.Version, Is.EqualTo("1.1"));
        Assert.That(receipt.Metadata, Is.EqualTo(next));
        var unchanged = await inventory.Artifact("sales-schema").WithReceiptMetadata(original).UpdateAsync(catalog);
        Assert.That(unchanged, Is.EqualTo(receipt));
        var reopened = await Inventory.OpenAsync<CatalogProvenance>(path);
        Assert.That(await reopened.FindAsync(directory), Is.EqualTo(receipt));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task UpdatePlan_CapturesMetadataWithoutChangingInventory(bool configureRequest)
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.1", ZipTestData.Create(("next.txt", "next"))));
        var inventory = new Inventory<HostMetadata>(Path.Combine(root.Path, "inventory.json"));
        var directory = Directory.CreateDirectory(Path.Combine(root.Path, "installed")).FullName;
        var current = new InstallationReceipt("sales-schema", "1.0", "offline", directory);
        await inventory.RecordAsync(current);
        var updater = new ArtifactUpdater(catalog, inventory);
        var metadata = new HostMetadata(true);
        var plan = configureRequest
            ? await inventory.Artifact("sales-schema").WithReceiptMetadata(metadata).PlanAsync(catalog, "1.1")
            : (await updater.PlanAsync(directory)).WithReceiptMetadata(metadata);

        Assert.That(await inventory.FindAsync(directory), Is.EqualTo(current));
        var receipt = await updater.ApplyAsync(plan);
        Assert.That(receipt.Metadata, Is.EqualTo(metadata));
        Assert.That(await inventory.FindAsync(directory), Is.EqualTo(receipt));
    }

    [Test]
    public async Task Update_RejectsWrongMetadataTypeBeforeFetching()
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.1", ZipTestData.Create(("next.txt", "next"))));
        var inventory = new Inventory<HostMetadata>(Path.Combine(root.Path, "inventory.json"));
        var directory = Directory.CreateDirectory(Path.Combine(root.Path, "installed")).FullName;
        var current = new InstallationReceipt("sales-schema", "1.0", "offline", directory);
        await inventory.RecordAsync(current);
        var updater = new ArtifactUpdater(catalog, inventory, _ => throw new AssertionException("Unexpected fetcher creation."));
        var plan = await updater.PlanAsync(directory);

        Assert.ThrowsAsync<ArgumentException>(() => updater.ApplyAsync(plan.WithReceiptMetadata(new CommitMetadata())));
        Assert.That(await inventory.FindAsync(directory), Is.EqualTo(current));
    }

    public sealed record HostMetadata(bool Active = false) : IArtifactMetadata;

    public sealed class CommitMetadata : IArtifactMetadata
    {
        [JsonIgnore]
        public Action? OnSerialize { get; init; }

        public bool Active
        {
            get
            {
                OnSerialize?.Invoke();
                return true;
            }
        }
    }
}
