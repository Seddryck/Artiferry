namespace Artiferry.Core.Testing;

public class InstallationInspectionTest
{
    [Test]
    public async Task InspectAll_ReportsEachReceiptWithoutChangingState()
    {
        using var root = new TestDirectory();
        var path = Path.Combine(root.Path, "inventory.json");
        var inventory = new Inventory(path);
        var missing = new InstallationReceipt("missing", "1.0", "local", Path.Combine(root.Path, "missing"));
        var invalid = missing with { Artifact = "invalid", Directory = Path.Combine(root.Path, "file") };
        var healthy = missing with { Artifact = "healthy", Directory = Path.Combine(root.Path, "installed") };
        await File.WriteAllTextAsync(invalid.Directory, "original");
        Directory.CreateDirectory(healthy.Directory);
        await inventory.RecordAsync(missing);
        await inventory.RecordAsync(invalid);
        await inventory.RecordAsync(healthy);
        var before = await File.ReadAllBytesAsync(path);

        var results = await inventory.InspectAllAsync();

        Assert.That(results.Select(result => result.Receipt), Is.EqualTo(await inventory.ListAsync()));
        Assert.That(results.Single(result => result.Receipt == missing).Status, Is.EqualTo(InstallationStatus.Missing));
        Assert.That(results.Single(result => result.Receipt == invalid).Status, Is.EqualTo(InstallationStatus.Invalid));
        Assert.That(results.Single(result => result.Receipt == healthy).Status, Is.EqualTo(InstallationStatus.Healthy));
        Assert.That(await inventory.InspectAsync(Path.Combine(root.Path, "unknown")), Is.Null);
        Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(before));
        Assert.That(Directory.Exists(missing.Directory), Is.False);
        Assert.That(await File.ReadAllTextAsync(invalid.Directory), Is.EqualTo("original"));
    }

    [Test]
    public async Task Inspect_ProvidesTypedReceiptAndRelativeFilesToHost()
    {
        using var root = new TestDirectory();
        var inventory = new Inventory<CatalogProvenance>(Path.Combine(root.Path, "inventory.json"));
        var directory = Path.Combine(root.Path, "installed");
        Directory.CreateDirectory(Path.Combine(directory, "bin"));
        await File.WriteAllTextAsync(Path.Combine(directory, "bin", "manifest.txt"), "driver.dll");
        var provenance = new CatalogProvenance("official", CatalogTrustMode.Unsigned, new string('a', 64));
        await inventory.RecordAsync(new("example", "1.0", "local", directory) { Metadata = provenance });

        var result = await inventory.InspectAsync(directory, async (receipt, files, token) =>
        {
            Assert.That(receipt.Metadata, Is.EqualTo(provenance));
            var manifest = files.Single(file => file.Name == "bin/manifest.txt");
            using var reader = new StreamReader(manifest.OpenRead());
            var required = await reader.ReadToEndAsync(token);
            return files.Any(file => file.Name == required) ? [] : [new("missing", "Missing driver", required)];
        });

        Assert.That(result!.Status, Is.EqualTo(InstallationStatus.Invalid));
        Assert.That(result.Violations.Single(), Is.EqualTo(new ArtifactViolation("missing", "Missing driver", "driver.dll")));
    }

    [Test]
    public async Task InspectAll_IsolatesValidationFailuresAndHonorsCancellation()
    {
        using var root = new TestDirectory();
        var inventory = new Inventory(Path.Combine(root.Path, "inventory.json"));
        foreach (var id in new[] { "first", "second" })
            await inventory.RecordAsync(new(id, "1.0", "local", Directory.CreateDirectory(Path.Combine(root.Path, id)).FullName));

        var results = await inventory.InspectAllAsync((receipt, _, _) => receipt.Artifact == "first"
            ? throw new InvalidDataException("Bad manifest")
            : ValueTask.FromResult<IReadOnlyList<ArtifactViolation>>([]));
        Assert.That(results.Single(result => result.Status == InstallationStatus.Invalid).Violations.Single().Code, Is.EqualTo("validation-error"));
        Assert.That(results.Single(result => result.Status == InstallationStatus.Healthy).Receipt.Artifact, Is.EqualTo("second"));

        using var cancellation = new CancellationTokenSource();
        Assert.ThrowsAsync<OperationCanceledException>(() => inventory.InspectAllAsync((_, _, _) =>
        {
            cancellation.Cancel();
            return ValueTask.FromResult<IReadOnlyList<ArtifactViolation>>([]);
        }, cancellation.Token));
    }

    [Test]
    public async Task Inspect_RejectsLinkedDirectoriesBeforeCallingTheHost()
    {
        using var root = new TestDirectory();
        var inventory = new Inventory(Path.Combine(root.Path, "inventory.json"));
        var directory = Directory.CreateDirectory(Path.Combine(root.Path, "installed")).FullName;
        await inventory.RecordAsync(new("example", "1.0", "local", directory));
        var outside = Directory.CreateDirectory(Path.Combine(root.Path, "outside")).FullName;
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(directory, "link"), outside);
        }
        catch (IOException error) when (OperatingSystem.IsWindows() && (error.HResult & 0xffff) == 1314)
        {
            Assert.Ignore("The test account cannot create symbolic links.");
        }

        var result = await inventory.InspectAsync(directory, (_, _, _) => throw new AssertionException("Unexpected validation."));
        Assert.That(result!.Status, Is.EqualTo(InstallationStatus.Unreadable));
    }
}
