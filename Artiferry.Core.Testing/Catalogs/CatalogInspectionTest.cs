using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Artiferry.Core.Testing;

public class CatalogInspectionTest
{
    [Test]
    public async Task Inspect_EmbeddedAndFile_ValidateWithoutOptionalDigest()
    {
        using var directory = new TestDirectory();
        var file = Path.Combine(directory.Path, "catalog.json");
        var fileSource = CatalogSource.FromFile(file);
        await File.WriteAllBytesAsync(file, CatalogDocumentTest.ExampleBytes());
        var embedded = CatalogSource.FromEmbeddedResource(GetType().Assembly, "catalog-1.0.json");

        foreach (var source in new[] { fileSource, embedded })
        {
            var inspection = await new CatalogReader().InspectAsync(source);

            Assert.That(inspection.Status, Is.EqualTo(CatalogInspectionStatus.Valid));
            Assert.That(inspection.Integrity, Is.EqualTo(CatalogIntegrity.NotConfigured));
            Assert.That(inspection.FormatVersion, Is.EqualTo("1.0"));
            Assert.That(inspection.ArtifactCount, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task Inspect_Https_ReadsOnlyCatalogAndRedactsUri()
    {
        var calls = 0;
        using var client = new HttpClient(new StubHttpHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(CatalogDocumentTest.ExampleBytes()),
            });
        }));
        var source = CatalogSource.FromHttps(new Uri("https://user:password@example.com/catalog?token=value#fragment"));

        var inspection = await new CatalogReader(client).InspectAsync(source);

        Assert.That(inspection.Status, Is.EqualTo(CatalogInspectionStatus.Valid));
        Assert.That(inspection.Source.DisplayName, Is.EqualTo("https://example.com/catalog"));
        Assert.That(calls, Is.EqualTo(1));
    }

    [TestCase("not json", CatalogDiagnosticCode.MalformedJson)]
    [TestCase("{\"schemaVersion\":\"2.0\"}", CatalogDiagnosticCode.UnsupportedFormatVersion)]
    [TestCase("{\"schemaVersion\":\"1.0\"}", CatalogDiagnosticCode.InvalidDocument)]
    public async Task Inspect_InvalidDocument_DistinguishesVerificationFromFormat(string content, CatalogDiagnosticCode diagnostic)
    {
        using var directory = new TestDirectory();
        var file = Path.Combine(directory.Path, "catalog.json");
        var bytes = Encoding.UTF8.GetBytes(content);
        await File.WriteAllBytesAsync(file, bytes);

        var reader = new CatalogReader();
        var verified = await reader.InspectAsync(CatalogSource.FromFile(file, Convert.ToHexString(SHA256.HashData(bytes))));
        var mismatch = await reader.InspectAsync(CatalogSource.FromFile(file, new string('a', 64)));

        Assert.That(verified.Status, Is.EqualTo(CatalogInspectionStatus.InvalidCatalog));
        Assert.That(verified.Integrity, Is.EqualTo(CatalogIntegrity.Verified));
        Assert.That(verified.DiagnosticCode, Is.EqualTo(diagnostic));
        Assert.That(mismatch.Status, Is.EqualTo(CatalogInspectionStatus.IntegrityCheckFailed));
        Assert.That(mismatch.Integrity, Is.EqualTo(CatalogIntegrity.Mismatch));
        Assert.That(mismatch.ArtifactCount, Is.Null);
    }

    [Test]
    public async Task Inspect_MissingSources_ReturnsDistinctDiagnostics()
    {
        using var directory = new TestDirectory();
        using var client = new HttpClient(new StubHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))));
        var reader = new CatalogReader(client);

        var missingFile = await reader.InspectAsync(CatalogSource.FromFile(Path.Combine(directory.Path, "missing.json"), new string('a', 64)));
        var missingResource = await reader.InspectAsync(CatalogSource.FromEmbeddedResource(GetType().Assembly, "missing.json"));
        var missingUrl = await reader.InspectAsync(CatalogSource.FromHttps(new Uri("https://example.com/missing")));

        Assert.That(missingFile.Status, Is.EqualTo(CatalogInspectionStatus.Unavailable));
        Assert.That(missingFile.Integrity, Is.EqualTo(CatalogIntegrity.NotChecked));
        Assert.That(missingFile.DiagnosticCode, Is.EqualTo(CatalogDiagnosticCode.FileNotFound));
        Assert.That(missingResource.DiagnosticCode, Is.EqualTo(CatalogDiagnosticCode.ResourceNotFound));
        Assert.That(missingUrl.DiagnosticCode, Is.EqualTo(CatalogDiagnosticCode.HttpFailure));
    }

    [Test]
    public async Task Inspect_DistinguishesTimeoutAndCallerCancellation()
    {
        using var client = new HttpClient(new StubHttpHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException();
        })) { Timeout = TimeSpan.FromMilliseconds(25) };
        var source = CatalogSource.FromHttps(new Uri("https://example.com/catalog"));
        var reader = new CatalogReader(client);

        var timeout = await reader.InspectAsync(source);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.That(timeout.DiagnosticCode, Is.EqualTo(CatalogDiagnosticCode.RequestTimeout));
        Assert.CatchAsync<OperationCanceledException>(async () => await reader.InspectAsync(source, cancellation.Token));
    }
}
