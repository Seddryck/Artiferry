using System.Net;
using System.Text.Json.Nodes;

namespace Artiferry.Core.Testing;

public class ArtifactInstallOptionsTest
{
    private static readonly Uri Download = new("https://releases.example/sales-schema-1.0.zip");

    [TestCase(false)]
    [TestCase(true)]
    public async Task Reinstall_UsesSelectedHttpsClientAndRecordsTypedMetadata(bool useDefaultSource)
    {
        using var root = new TestDirectory();
        var zip = ZipTestData.Create(("data.txt", "verified"));
        var catalog = await CreateCatalogAsync(root.Path, zip, useDefaultSource);
        var path = Path.Combine(root.Path, "inventory.json");
        var inventory = new Inventory<ConnectorMetadata>(path);
        var destination = Path.Combine(root.Path, "installed");
        await catalog.Artifact("sales-schema", "1.0").FromSource("offline").InstallAsync(destination, inventory);
        var marker = Path.Combine(destination, "previous.txt");
        await File.WriteAllTextAsync(marker, "keep until promotion");
        var requests = new List<Uri>();
        using var client = CreateClient(zip, requests);
        var metadata = new ConnectorMetadata(true, "approved");
        var checks = 0;
        var request = catalog.Artifact("sales-schema", "1.0")
            .WithHttpClient(client)
            .WithReceiptMetadata(metadata)
            .ReplaceExisting()
            .AddValidation(async (files, token) =>
            {
                checks++;
                Assert.That(File.Exists(marker), Is.True);
                using var reader = new StreamReader(files.Single().OpenRead());
                Assert.That(await reader.ReadToEndAsync(token), Is.EqualTo("verified"));
                return [];
            });
        if (!useDefaultSource)
            request.FromSource("releases");

        await request.ValidateAsync();
        Assert.That(File.Exists(marker), Is.True);
        var receipt = await request.InstallAsync(destination, inventory);

        Assert.That(checks, Is.EqualTo(2));
        Assert.That(requests, Is.EqualTo(new[] { Download, Download }));
        Assert.That(File.Exists(marker), Is.False);
        Assert.That(await File.ReadAllTextAsync(Path.Combine(destination, "data.txt")), Is.EqualTo("verified"));
        Assert.That(receipt, Is.EqualTo(new InstallationReceipt("sales-schema", "1.0", "releases", destination) { Metadata = metadata }));
        var reopened = await Inventory.OpenAsync<ConnectorMetadata>(path);
        Assert.That(await reopened.ListAsync(), Is.EqualTo(new[] { receipt }));
        Assert.That(await client.GetByteArrayAsync(Download), Is.EqualTo(zip));
    }

    [TestCase("digest")]
    [TestCase("validation")]
    [TestCase("cancel")]
    public async Task FailedReplacement_PreservesFilesAndReceipt(string failure)
    {
        using var root = new TestDirectory();
        var zip = ZipTestData.Create(("data.txt", "replacement"));
        var catalog = await CreateCatalogAsync(root.Path, zip);
        var path = Path.Combine(root.Path, "inventory.json");
        var inventory = new Inventory<ConnectorMetadata>(path);
        var destination = Directory.CreateDirectory(Path.Combine(root.Path, "installed")).FullName;
        var marker = Path.Combine(destination, "previous.txt");
        await File.WriteAllTextAsync(marker, "previous");
        await inventory.RecordAsync(new("sales-schema", "1.0", "offline", destination) { Metadata = new ConnectorMetadata(false, "old") });
        var original = await File.ReadAllBytesAsync(path);
        using var cancellation = new CancellationTokenSource();
        var requests = new List<Uri>();
        using var client = CreateClient(failure == "digest" ? [0] : zip, requests);
        var checks = 0;
        var request = catalog.Artifact("sales-schema", "1.0").FromSource("releases")
            .WithReceiptMetadata(new ConnectorMetadata(true, "new")).WithHttpClient(client).ReplaceExisting()
            .AddValidation((_, _) =>
            {
                checks++;
                if (failure == "cancel")
                    cancellation.Cancel();
                return ValueTask.FromResult<IReadOnlyList<ArtifactViolation>>([new("reject", "Invalid package")]);
            });

        Task<InstallationReceipt> InstallAsync() => request.InstallAsync(destination, inventory, cancellation.Token);
        if (failure == "digest")
            Assert.That(Assert.ThrowsAsync<ArtifactArchiveException>(() => InstallAsync())!.Code, Is.EqualTo(ArtifactArchiveError.DigestMismatch));
        else if (failure == "validation")
            Assert.ThrowsAsync<ArtifactValidationException>(() => InstallAsync());
        else
            Assert.CatchAsync<OperationCanceledException>(() => InstallAsync());

        Assert.That(checks, Is.EqualTo(failure == "digest" ? 0 : 1));
        Assert.That(requests, Is.EqualTo(new[] { Download }));
        Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(original));
        Assert.That(await File.ReadAllTextAsync(marker), Is.EqualTo("previous"));
        Assert.That(File.Exists(Path.Combine(destination, "data.txt")), Is.False);
        Assert.That(Directory.GetDirectories(root.Path, "artiferry-stage-*"), Is.Empty);
    }

    [Test]
    public async Task Options_StayOnOneRequestAndWorkWithoutInventory()
    {
        using var root = new TestDirectory();
        var zip = ZipTestData.Create(("data.txt", "payload"));
        var catalog = await CreateCatalogAsync(root.Path, zip);
        var requests = new List<Uri>();
        using var client = CreateClient(zip, requests);
        var metadata = new ConnectorMetadata(true, "approved");
        var configured = catalog.Artifact("sales-schema").WithHttpClient(client).WithReceiptMetadata(metadata).ReplaceExisting();
        Assert.ThrowsAsync<ArgumentException>(() => configured.ValidateAsync());
        var destination = Path.Combine(root.Path, "installed");
        var receipt = await configured.FromSource("releases").InstallAsync(destination);
        Assert.That(receipt.Metadata, Is.EqualTo(metadata));

        var plain = catalog.Artifact("sales-schema");
        Assert.Throws<ArgumentNullException>(() => plain.WithHttpClient(null!));
        Assert.Throws<ArgumentNullException>(() => plain.WithReceiptMetadata(null!));
        Assert.ThrowsAsync<IOException>(() => plain.InstallAsync(destination));
        var other = await plain.InstallAsync(Path.Combine(root.Path, "other"));
        Assert.That(other.Source, Is.EqualTo("offline"));
        Assert.That(other.Metadata, Is.Null);
        Assert.That(requests, Is.EqualTo(new[] { Download }));
    }

    private static Task<Catalog> CreateCatalogAsync(string directory, byte[] zip, bool defaultHttps = false)
        => OfflineTestCatalog.CreateAsync(directory, [new("1.0", zip)], document =>
        {
            document["sources"]!["releases"] = JsonNode.Parse(
                """{"type":"https-zip","base":"https://releases.example/","template":"{id}-{version}.zip"}""");
            if (defaultHttps)
                document["defaultSource"] = "releases";
        });

    private static HttpClient CreateClient(byte[] content, List<Uri> requests)
        => new(new StubHttpHandler((request, _) =>
        {
            requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) });
        }));

    private sealed record ConnectorMetadata(bool Active, string Provenance) : IArtifactMetadata;
}
