using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Artiferry.Core.Testing;

public class CatalogContentTest
{
    [Test]
    public async Task Read_ContentVerifiesCurrentStreamPositionAndLeavesStreamOpen()
    {
        var bytes = CatalogDocumentTest.ExampleBytes();
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        using var stream = new MemoryStream([0, .. bytes]);
        stream.Position = 1;
        var reader = new CatalogReader();

        var catalog = await reader.ReadAsync(stream, expectedSha256: digest);
        var inspection = await reader.InspectAsync(bytes, expectedSha256: digest);

        Assert.That(catalog.Artifacts, Has.Count.EqualTo(1));
        Assert.That(stream.CanRead, Is.True);
        Assert.That(inspection.Source.Kind, Is.EqualTo(CatalogSourceKind.Bytes));
        Assert.That(inspection.Integrity, Is.EqualTo(CatalogIntegrity.Verified));
    }

    [Test]
    public async Task Read_ContentReportsDigestAndParsingFailures()
    {
        var reader = new CatalogReader();
        using var stream = new MemoryStream("not JSON"u8.ToArray());
        var invalid = Assert.ThrowsAsync<CatalogReadException>(async () => await reader.ReadAsync(stream));
        var mismatched = await reader.InspectAsync(CatalogDocumentTest.ExampleBytes(), expectedSha256: new string('0', 64));

        Assert.That(invalid!.Inspection.Source.Kind, Is.EqualTo(CatalogSourceKind.Stream));
        Assert.That(invalid.Inspection.DiagnosticCode, Is.EqualTo(CatalogDiagnosticCode.MalformedJson));
        Assert.That(stream.CanRead, Is.True);
        Assert.That(mismatched.DiagnosticCode, Is.EqualTo(CatalogDiagnosticCode.DigestMismatch));
    }

    [Test]
    public async Task Read_ContentResolvesRelativeArchivesAgainstProvidedBase()
    {
        using var root = new TestDirectory();
        var json = JsonNode.Parse(CatalogDocumentTest.ExampleBytes())!;
        json["sources"] = JsonNode.Parse("""{"local":{"type":"file-zip","base":"./archives","template":"{id}-{version}.zip"}}""");
        json["defaultSource"] = "local";
        var bytes = Encoding.UTF8.GetBytes(json.ToJsonString());
        var reader = new CatalogReader();
        var error = Assert.ThrowsAsync<CatalogReadException>(async () => await reader.ReadAsync(bytes));
        var catalog = await reader.ReadAsync(bytes, baseDirectory: root.Path);

        Assert.That(error!.Inspection.DiagnosticCode, Is.EqualTo(CatalogDiagnosticCode.InvalidDocument));
        Assert.That(catalog.Artifacts.Single().GetSource().DisplayName, Is.EqualTo(Path.Combine(root.Path, "archives", "sales-schema-1.0.zip")));
    }

    [Test]
    public void Read_ContentPropagatesCancellationWithoutClosingStream()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var stream = new MemoryStream(CatalogDocumentTest.ExampleBytes());
        var reader = new CatalogReader();

        Assert.CatchAsync<OperationCanceledException>(async () => await reader.ReadAsync(stream, cancellationToken: cancellation.Token));
        Assert.CatchAsync<OperationCanceledException>(async () =>
            await reader.ReadAsync(CatalogDocumentTest.ExampleBytes(), cancellationToken: cancellation.Token));
        Assert.That(stream.CanRead, Is.True);
        Assert.That(stream.Position, Is.Zero);
    }
}
