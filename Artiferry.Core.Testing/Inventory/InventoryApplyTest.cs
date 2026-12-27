using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Artiferry.Core.Testing;

public class InventoryApplyTest
{
    [Test]
    public async Task Command_ReproducesCopiedInventoryAndRepeatsWithoutArchives()
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path,
            [new("1.0", Zip("first")), new("2.0", Zip("second"))], document =>
            {
                document["sources"]!["other"] = JsonNode.Parse(
                    """{"type":"file-zip","base":"./missing","template":"{version}.zip"}""");
                document["defaultSource"] = "other";
            });
        var original = Path.Combine(root.Path, "original.json");
        var inventory = new Inventory<Activation>(original);
        var machine = Path.Combine(root.Path, "installations");
        var first = Path.Combine(machine, "one");
        var second = Path.Combine(machine, "two");
        await catalog.Artifact("sales-schema", "1.0").FromSource("offline").WithReceiptMetadata(new Activation(true))
            .InstallAsync(first, inventory);
        await catalog.Artifact("sales-schema", "2.0").FromSource("offline").InstallAsync(second, inventory);
        var expected = await inventory.ListAsync();
        var snapshot = Path.Combine(Directory.CreateDirectory(Path.Combine(root.Path, "profiles")).FullName, "ci.lock.json");
        File.Copy(original, snapshot);
        var lockedBytes = await File.ReadAllBytesAsync(snapshot);
        Directory.Move(machine, Path.Combine(root.Path, "original installations"));
        var livePath = Path.Combine(root.Path, "live inventory.json");

        await RunApplyAsync(root.Path, 0);

        var live = await Inventory.OpenAsync<Activation>(livePath);
        Assert.That(await live.ListAsync(), Is.EquivalentTo(expected));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(first, "payload.txt")), Is.EqualTo("first"));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(second, "payload.txt")), Is.EqualTo("second"));
        Assert.That(await File.ReadAllBytesAsync(snapshot), Is.EqualTo(lockedBytes));
        Directory.Move(Path.Combine(root.Path, "archives"), Path.Combine(root.Path, "disconnected"));
        File.SetLastWriteTimeUtc(livePath, DateTime.UtcNow.AddDays(-1));
        var timestamp = File.GetLastWriteTimeUtc(livePath);

        await RunApplyAsync(root.Path, 0);

        Assert.That(File.GetLastWriteTimeUtc(livePath), Is.EqualTo(timestamp));
        Assert.That(await live.ListAsync(), Is.EquivalentTo(expected));
        Assert.That(await File.ReadAllBytesAsync(snapshot), Is.EqualTo(lockedBytes));
    }

    [TestCase("missing")]
    [TestCase("invalid-json")]
    [TestCase("malformed")]
    [TestCase("relative")]
    [TestCase("duplicate")]
    public async Task InvalidSnapshot_RejectsWholeFileBeforeChanges(string problem)
    {
        using var root = new TestDirectory();
        await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", Zip("first")));
        var directory = Path.Combine(root.Path, "first");
        var snapshot = Path.Combine(Directory.CreateDirectory(Path.Combine(root.Path, "profiles")).FullName, "ci.lock.json");
        var first = Receipt(directory);
        var last = problem switch
        {
            "malformed" => first with { Source = "" },
            "relative" => first with { Directory = "./relative" },
            _ => first with { Directory = directory + Path.DirectorySeparatorChar },
        };
        var json = problem == "invalid-json" ? "[" : JsonSerializer.Serialize(new[] { first, last });
        if (problem != "missing")
            await File.WriteAllTextAsync(snapshot, json);

        await RunApplyAsync(root.Path, 1);

        Assert.That(Directory.Exists(directory), Is.False);
        Assert.That(Directory.GetFiles(root.Path, "live inventory.json*"), Is.Empty);
        if (problem != "missing")
            Assert.That(await File.ReadAllTextAsync(snapshot), Is.EqualTo(json));
    }

    [TestCase("version")]
    [TestCase("source")]
    [TestCase("host")]
    public async Task UnavailableLastEntry_DoesNotSubstituteOrInstallEarlierEntries(string problem)
    {
        using var root = new TestDirectory();
        var requires = JsonNode.Parse("""[{"type":"dotnet-tfm","anyOf":["net8.0"]}]""");
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path,
            [new("1.0", Zip("first")), new("2.0", Zip("second"), problem == "host" ? requires : null)], configure: null);
        var snapshot = Path.Combine(root.Path, "lock.json");
        var desired = new Inventory(snapshot);
        var first = Receipt(Path.Combine(root.Path, "one"));
        var second = Receipt(Path.Combine(root.Path, "two")) with
        {
            Version = problem == "version" ? "9.0" : "2.0",
            Source = problem == "source" ? "missing" : "offline",
        };
        await desired.RecordAsync(first);
        await desired.RecordAsync(second);
        var live = new Inventory(Path.Combine(root.Path, "live.json"));
        var host = new ArtifactHostContext("net10.0", "linux-x64", []);

        var error = problem == "host" ? typeof(ArtifactCompatibilityException) : typeof(KeyNotFoundException);
        Assert.ThrowsAsync(Is.TypeOf(error), () => live.ApplyLockAsync(snapshot, catalog, host));
        Assert.That(await live.ListAsync(), Is.Empty);
        Assert.That(Directory.Exists(first.Directory) || Directory.Exists(second.Directory), Is.False);
    }

    [Test]
    public async Task Apply_DowngradesRepairsMissingFilesAndUpdatesMetadataIndependently()
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", Zip("old")), ("2.0", Zip("new")));
        var live = new Inventory<Activation>(Path.Combine(root.Path, "live.json"));
        var directory = Path.Combine(root.Path, "installed");
        await catalog.Artifact("sales-schema", "2.0").InstallAsync(directory, live);
        var other = await catalog.Artifact("sales-schema", "2.0").InstallAsync(Path.Combine(root.Path, "unrelated"), live);
        var snapshot = Path.Combine(root.Path, "lock.json");
        var desired = new Inventory<Activation>(snapshot);
        var requested = Receipt(directory) with { Metadata = new Activation(true) };
        await desired.RecordAsync(requested);

        Assert.That(await live.ApplyLockAsync(snapshot, catalog), Is.EqualTo(1));
        Assert.That(await live.FindAsync(directory), Is.EqualTo(requested));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(directory, "payload.txt")), Is.EqualTo("old"));
        Directory.Move(directory, Path.Combine(root.Path, "displaced"));
        Assert.That(await live.ApplyLockAsync(snapshot, catalog), Is.EqualTo(1));
        Assert.That(Directory.Exists(directory), Is.True);
        Directory.Move(Path.Combine(root.Path, "archives"), Path.Combine(root.Path, "disconnected"));
        await desired.RecordAsync(requested with { Metadata = new Activation(false) });
        Assert.That(await live.ApplyLockAsync(snapshot, catalog), Is.EqualTo(1));
        Assert.That((await live.FindAsync(directory))!.Metadata, Is.EqualTo(new Activation(false)));
        Assert.That(await live.FindAsync(other.Directory), Is.EqualTo(other));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(other.Directory, "payload.txt")), Is.EqualTo("new"));
    }

    [TestCase("unmanaged")]
    [TestCase("different")]
    [TestCase("nested")]
    [TestCase("lock-inside")]
    public async Task Conflict_PreservesFilesAndReceipts(string conflict)
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", Zip("replacement")));
        var directory = Directory.CreateDirectory(Path.Combine(root.Path, "existing")).FullName;
        var marker = Path.Combine(directory, "keep.txt");
        await File.WriteAllTextAsync(marker, "unrelated");
        var live = new Inventory(Path.Combine(root.Path, "live.json"));
        if (conflict != "unmanaged")
            await live.RecordAsync(Receipt(directory) with { Artifact = conflict == "different" ? "other" : "sales-schema", Version = "2.0" });
        if (conflict == "nested")
            await live.RecordAsync(Receipt(Path.Combine(directory, "child")));
        var before = await live.ListAsync();
        var snapshot = Path.Combine(conflict == "lock-inside" ? directory : root.Path, "lock.json");
        await File.WriteAllTextAsync(snapshot, JsonSerializer.Serialize(new[] { Receipt(directory) }));
        var bytes = await File.ReadAllBytesAsync(snapshot);

        var error = conflict == "lock-inside" ? typeof(ArgumentException) : typeof(IOException);
        Assert.ThrowsAsync(Is.TypeOf(error), () => live.ApplyLockAsync(snapshot, catalog));
        Assert.That(await live.ListAsync(), Is.EqualTo(before));
        Assert.That(await File.ReadAllTextAsync(marker), Is.EqualTo("unrelated"));
        Assert.That(await File.ReadAllBytesAsync(snapshot), Is.EqualTo(bytes));
    }

    [Test]
    public async Task DigestFailure_RecordsOnlySuccessfulInstallsAndPreservesLock()
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", Zip("first")), ("2.0", Zip("second")));
        await File.WriteAllBytesAsync(Path.Combine(root.Path, "archives", "sales-schema-2.0.zip"), [0]);
        var snapshot = Path.Combine(root.Path, "lock.json");
        var desired = new Inventory(snapshot);
        var first = Receipt(Path.Combine(root.Path, "first"));
        var second = Receipt(Path.Combine(root.Path, "second")) with { Version = "2.0" };
        await desired.RecordAsync(first);
        await desired.RecordAsync(second);
        var bytes = await File.ReadAllBytesAsync(snapshot);
        var live = new Inventory(Path.Combine(root.Path, "live.json"));

        Assert.ThrowsAsync<ArgumentException>(() => desired.ApplyLockAsync(snapshot, catalog));
        var error = Assert.ThrowsAsync<ArtifactArchiveException>(() => live.ApplyLockAsync(snapshot, catalog));
        Assert.That(error!.Code, Is.EqualTo(ArtifactArchiveError.DigestMismatch));
        Assert.That(await live.ListAsync(), Is.EqualTo(new[] { first }));
        Assert.That(Directory.Exists(second.Directory), Is.False);
        Assert.That(await File.ReadAllBytesAsync(snapshot), Is.EqualTo(bytes));
    }

    private static InstallationReceipt Receipt(string directory) => new("sales-schema", "1.0", "offline", directory);

    private static byte[] Zip(string text) => ZipTestData.Create(("payload.txt", text));

    private static async Task RunApplyAsync(string root, int expectedExitCode)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            ArgumentList =
            {
                Path.Combine(TestContext.CurrentContext.TestDirectory, "Artiferry.Cli.dll"), "apply",
                "--lock", "./profiles/ci.lock.json", "--catalog", "./catalog.json", "--inventory", "./live inventory.json",
            },
        };
        using var process = Process.Start(start)!;
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.That(process.ExitCode, Is.EqualTo(expectedExitCode), await stderr + await stdout);
        if (expectedExitCode != 0)
            Assert.That(await stderr, Is.Not.Empty);
    }

    private sealed record Activation(bool Active) : IArtifactMetadata;
}
