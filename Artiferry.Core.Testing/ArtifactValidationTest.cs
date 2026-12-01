using System.Net;
using System.Text.Json;

namespace Artiferry.Core.Testing;

public class ArtifactValidationTest
{
    [Test]
    public async Task Install_ValidatesNormalizedFilesAndUsesTheSameFetch()
    {
        using var root = new TestDirectory();
        var destination = Path.Combine(root.Path, "installed");
        var zip = ZipTestData.Create(("bin/", ""), (@"bin\provider.dll", "library"), ("provider-pack.json", "{}"));
        var fetches = 0;
        using var client = new HttpClient(new StubHttpHandler((_, _) =>
        {
            fetches++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) });
        }));
        var source = new ArtifactSource("releases", ArtifactSourceKind.HttpsZip, "provider", "1.0",
            ArtifactFetcherTest.Digest(zip), "https://example.com/provider.zip", null);
        var installer = new ArtifactInstaller(new ArtifactFetcher(source, client));

        Assert.That(installer.AddValidation(async (files, token) =>
        {
            Assert.That(Directory.Exists(destination), Is.False);
            Assert.That(Directory.GetDirectories(root.Path), Is.Empty);
            Assert.That(files.Select(file => file.Name), Is.EqualTo(new[] { "bin/provider.dll", "provider-pack.json" }));
            Assert.That(((IList<ArtifactFile>)files).IsReadOnly, Is.True);
            var file = files[0];
            using var first = file.OpenRead();
            using var second = file.OpenRead();
            Assert.That(first, Is.Not.SameAs(second));
            Assert.That(first.CanWrite || second.CanWrite, Is.False);
            Assert.That(first.ReadByte(), Is.EqualTo((int)'l'));
            using var reader = new StreamReader(second);
            Assert.That(await reader.ReadToEndAsync(token), Is.EqualTo("library"));
            return [];
        }), Is.SameAs(installer));

        await installer.InstallAsync(destination);

        Assert.That(fetches, Is.EqualTo(1));
        Assert.That(File.ReadAllText(Path.Combine(destination, "bin", "provider.dll")), Is.EqualTo("library"));
    }

    [Test]
    public async Task ValidateAndInstall_CollectViolationsInOrderAndPreserveDestination()
    {
        using var root = new TestDirectory();
        var zip = ZipTestData.Create(("provider-pack.json", """["first.dll","second.dll"]"""));
        var fetcher = await ZipTestData.CreateFetcherAsync(Path.Combine(root.Path, "archive.zip"), zip);
        var destination = Directory.CreateDirectory(Path.Combine(root.Path, "installed")).FullName;
        await File.WriteAllTextAsync(Path.Combine(destination, "old.txt"), "old");
        var order = new List<int>();
        var installer = new ArtifactInstaller(fetcher)
            .AddValidation(async (files, token) =>
            {
                order.Add(1);
                using var manifest = files.Single().OpenRead();
                var required = await JsonSerializer.DeserializeAsync<string[]>(manifest, cancellationToken: token);
                return required!.Where(name => files.All(file => file.Name != name))
                    .Select(name => new ArtifactViolation("assembly-missing", "Required assembly is missing.", name)).ToArray();
            })
            .AddValidation((_, _) =>
            {
                order.Add(2);
                throw new InvalidOperationException("Bad manifest.");
            })
            .AddValidation((_, _) =>
            {
                order.Add(3);
                return ValueTask.FromResult<IReadOnlyList<ArtifactViolation>>([new("extra", "Final check.")]);
            });

        var dry = Assert.ThrowsAsync<ArtifactValidationException>(async () => await installer.ValidateAsync());
        var install = Assert.ThrowsAsync<ArtifactValidationException>(async () => await installer.InstallAsync(destination, true));

        Assert.That(order, Is.EqualTo(new[] { 1, 2, 3, 1, 2, 3 }));
        Assert.That(dry!.Violations, Is.EqualTo(install!.Violations));
        Assert.That(install.Violations.Select(violation => violation.Code),
            Is.EqualTo(new[] { "assembly-missing", "assembly-missing", "validation-error", "extra" }));
        Assert.That(install.Violations.Take(2).Select(violation => violation.FileName), Is.EqualTo(new[] { "first.dll", "second.dll" }));
        Assert.That(install.Message, Does.Contain("first.dll").And.Contain("Bad manifest."));
        Assert.That(File.ReadAllText(Path.Combine(destination, "old.txt")), Is.EqualTo("old"));
        Assert.That(Directory.GetDirectories(root.Path), Is.EqualTo(new[] { destination }));
    }

    [TestCase("traversal")]
    [TestCase("duplicate")]
    [TestCase("conflict")]
    public async Task Validate_RejectsUnsafeOrConflictingPathsBeforeAnyCallback(string kind)
    {
        using var root = new TestDirectory();
        var zip = kind switch
        {
            "traversal" => ZipTestData.Create(("safe.dll", "safe"), (@"..\escape.dll", "unsafe")),
            "duplicate" => ZipTestData.Create(("bin/file.dll", "first"), (@"bin\file.dll", "second")),
            _ => ZipTestData.Create(("bin/file.dll", "file"), ("bin", "conflict")),
        };
        var fetcher = await ZipTestData.CreateFetcherAsync(Path.Combine(root.Path, "archive.zip"), zip);
        var validationRan = false;
        var installer = new ArtifactInstaller(fetcher).AddValidation((_, _) =>
        {
            validationRan = true;
            return ValueTask.FromResult<IReadOnlyList<ArtifactViolation>>([]);
        });

        Assert.ThrowsAsync<ArtifactArchiveException>(async () => await installer.ValidateAsync());
        Assert.That(validationRan, Is.False);
    }

    [Test]
    [Platform("Win")]
    public async Task Validate_RejectsWindowsDeviceNames()
    {
        using var root = new TestDirectory();
        var zip = ZipTestData.Create(("bin/COM1.txt", "unsafe"));
        var fetcher = await ZipTestData.CreateFetcherAsync(Path.Combine(root.Path, "archive.zip"), zip);
        var installer = new ArtifactInstaller(fetcher);

        Assert.ThrowsAsync<ArtifactArchiveException>(async () => await installer.ValidateAsync());
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Updater_ValidationFailureOrCancellation_PreservesDestinationAndInventory(bool cancel)
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.1", ZipTestData.Create(("new.txt", "new"))));
        var destination = Directory.CreateDirectory(Path.Combine(root.Path, "installed")).FullName;
        await File.WriteAllTextAsync(Path.Combine(destination, "old.txt"), "old");
        var receipt = new InstallationReceipt("sales-schema", "1.0", "offline", destination);
        var inventory = new InstallationInventory(Path.Combine(root.Path, "inventory.json"));
        await inventory.RecordAsync(receipt);
        using var cts = new CancellationTokenSource();
        var laterRan = false;
        var updater = new ArtifactUpdater(catalog, inventory)
            .AddValidation((_, token) =>
            {
                if (cancel)
                    cts.Cancel();
                token.ThrowIfCancellationRequested();
                return ValueTask.FromResult<IReadOnlyList<ArtifactViolation>>([new("invalid", "Rejected upgrade.")]);
            })
            .AddValidation((_, _) =>
            {
                laterRan = true;
                return ValueTask.FromResult<IReadOnlyList<ArtifactViolation>>([]);
            });
        var plan = await updater.PlanAsync(destination);

        if (cancel)
        {
            Assert.CatchAsync<OperationCanceledException>(async () => await updater.ApplyAsync(plan, cts.Token));
        }
        else
        {
            Assert.ThrowsAsync<ArtifactValidationException>(async () => await updater.ApplyAsync(plan, cts.Token));
        }

        Assert.That(laterRan, Is.EqualTo(!cancel));
        Assert.That(await inventory.FindAsync(destination), Is.EqualTo(receipt));
        Assert.That(File.ReadAllText(Path.Combine(destination, "old.txt")), Is.EqualTo("old"));
        Assert.That(File.Exists(Path.Combine(destination, "new.txt")), Is.False);
    }
}
