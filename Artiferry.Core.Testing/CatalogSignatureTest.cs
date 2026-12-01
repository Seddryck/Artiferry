using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Artiferry.Core.Testing;

public class CatalogSignatureTest
{
    [Test]
    public void Verify_AuthenticatesExactBytesAndReportsTrustedKeyId()
    {
        using var privateKey = RSA.Create(2048);
        using var publicKey = RSA.Create();
        publicKey.ImportParameters(privateKey.ExportParameters(includePrivateParameters: false));
        var trusted = new Dictionary<string, RSA> { ["release-a"] = publicKey };
        var catalog = CatalogDocumentTest.ExampleBytes();
        var envelope = CatalogSignature.Sign(catalog, "release-a", privateKey);

        var verified = CatalogSignature.Verify(catalog, envelope, trusted);
        var changed = CatalogSignature.Verify([.. catalog, 10], envelope, trusted);

        Assert.That(verified.IsValid, Is.True);
        Assert.That(verified.KeyId, Is.EqualTo("release-a"));
        Assert.That(changed.Status, Is.EqualTo(CatalogSignatureStatus.InvalidSignature));
    }

    [Test]
    public void Verify_RejectsTamperedSignatureAndUnknownOrWrongKeys()
    {
        using var privateKey = RSA.Create(2048);
        using var otherKey = RSA.Create(2048);
        var catalog = CatalogDocumentTest.ExampleBytes();
        var envelope = CatalogSignature.Sign(catalog, "Release-A", privateKey);
        var json = JsonNode.Parse(envelope)!;
        var signature = Convert.FromBase64String((string)json["signature"]!);
        signature[^1] ^= 1;
        json["signature"] = Convert.ToBase64String(signature);
        var tampered = System.Text.Encoding.UTF8.GetBytes(json.ToJsonString());

        Assert.That(CatalogSignature.Verify(catalog, tampered, new Dictionary<string, RSA> { ["Release-A"] = privateKey }).Status,
            Is.EqualTo(CatalogSignatureStatus.InvalidSignature));
        Assert.That(CatalogSignature.Verify(catalog, envelope, new Dictionary<string, RSA> { ["Release-A"] = otherKey }).Status,
            Is.EqualTo(CatalogSignatureStatus.InvalidSignature));
        var untrusted = new Dictionary<string, RSA>(StringComparer.OrdinalIgnoreCase) { ["release-a"] = privateKey };
        Assert.That(CatalogSignature.Verify(catalog, envelope, untrusted).Status, Is.EqualTo(CatalogSignatureStatus.UnknownKey));

        var renamed = JsonNode.Parse(envelope)!;
        renamed["keyId"] = "Alias";
        var alias = System.Text.Encoding.UTF8.GetBytes(renamed.ToJsonString());
        Assert.That(CatalogSignature.Verify(catalog, alias, new Dictionary<string, RSA> { ["Alias"] = privateKey }).Status,
            Is.EqualTo(CatalogSignatureStatus.InvalidSignature));
    }

    [TestCase("{}")]
    [TestCase("""{"schemaVersion":1,"algorithm":"rsa-pss-sha256","keyId":"release","signature":"***"}""")]
    [TestCase("""{"schemaVersion":1,"algorithm":"unknown","keyId":"release","signature":"AQ=="}""")]
    [TestCase("""{"schemaVersion":1,"algorithm":"rsa-pss-sha256","keyId":"release","keyId":"other","signature":"AQ=="}""")]
    public void Verify_MalformedEnvelopeHasDistinctResult(string envelope)
    {
        var result = CatalogSignature.Verify(CatalogDocumentTest.ExampleBytes(), System.Text.Encoding.UTF8.GetBytes(envelope),
            new Dictionary<string, RSA>());

        Assert.That(result.Status, Is.EqualTo(CatalogSignatureStatus.MalformedSignature));
    }
}
