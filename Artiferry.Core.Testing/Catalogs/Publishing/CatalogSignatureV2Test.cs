using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Artiferry.Core.Testing;

public class CatalogSignatureV2Test
{
    private static readonly DateTimeOffset Expiry = new DateTimeOffset(2030, 1, 2, 4, 4, 5, TimeSpan.FromHours(1)).AddTicks(123);
    private static readonly byte[] CatalogBytes = [0, 10, 255, 13];

    [Test]
    public void Verify_BindsExactFrameAndReturnsStableIdentity()
    {
        using var key = RSA.Create(2048);
        using var publicKey = RSA.Create();
        publicKey.ImportSubjectPublicKeyInfo(key.ExportSubjectPublicKeyInfo(), out _);
        var fingerprint = ArtifactTestData.Digest(publicKey.ExportSubjectPublicKeyInfo());
        Assert.That(CatalogSignature.DeriveKeyId(key), Is.EqualTo("sha256-" + fingerprint[7..]));
        var keys = new Dictionary<string, RSA> { ["Key"] = publicKey };
        var first = CatalogSignature.Sign(CatalogBytes, "Key", key, "PROD", 7, Expiry);
        var second = CatalogSignature.Sign(CatalogBytes, "Key", key, "prod", 7, Expiry.ToUniversalTime());
        var clock = new TestClock(Expiry.AddTicks(-1));
        var verified = CatalogSignature.Verify(CatalogBytes, first, keys, "Prod", 7, clock);
        var again = CatalogSignature.Verify(CatalogBytes, second, keys, "prod", timeProvider: clock);
        byte[] frame = [.. "Artiferry.CatalogSignature/v2\nprod\nKey\n7\n2030-01-02T03:04:05.0000123Z\n"u8, .. CatalogBytes];

        Assert.That(verified.IsValid, Is.True);
        Assert.That(verified.Claims!.SourceId, Is.EqualTo("prod"));
        Assert.That(verified.Claims.KeyId, Is.EqualTo("Key"));
        Assert.That(verified.Claims.KeyFingerprint, Is.EqualTo(fingerprint));
        Assert.That(verified.Claims.Revision, Is.EqualTo(7));
        Assert.That(verified.Claims.ExpiresAt, Is.EqualTo(Expiry.ToUniversalTime()));
        Assert.That(verified.Claims.PayloadDigest, Is.EqualTo(ArtifactTestData.Digest(frame)));
        Assert.That(second, Is.Not.EqualTo(first));
        Assert.That(again.Claims!.PayloadDigest, Is.EqualTo(verified.Claims.PayloadDigest));
        Assert.That(CatalogSignature.Verify(CatalogBytes, first, keys, "test", timeProvider: clock).Status,
            Is.EqualTo(CatalogSignatureStatus.SourceMismatch));
        Assert.That(CatalogSignature.Verify(CatalogBytes, first, keys, "prod", 8, clock).Status,
            Is.EqualTo(CatalogSignatureStatus.RevisionTooLow));

        foreach (var now in new[] { Expiry, Expiry.AddTicks(1) })
        {
            clock.Now = now;
            var expired = CatalogSignature.Verify(CatalogBytes, first, keys, "prod", timeProvider: clock);
            Assert.That(expired.Status, Is.EqualTo(CatalogSignatureStatus.Expired));
            Assert.That(expired.Claims, Is.Null);
        }
    }

    [Test]
    public void Verify_RejectsChangesToEachAuthenticatedField()
    {
        using var key = RSA.Create(2048);
        var keys = new Dictionary<string, RSA> { ["Key"] = key, ["alias"] = key };
        var envelope = CatalogSignature.Sign(CatalogBytes, "Key", key, "prod", 7, Expiry);
        var clock = new TestClock(DateTimeOffset.UnixEpoch);
        var changes = new Dictionary<string, JsonNode?>
        {
            ["sourceId"] = "test",
            ["keyId"] = "alias",
            ["revision"] = 8,
            ["expiresAt"] = "2030-01-02T03:04:05.0000124Z",
            ["signature"] = Convert.ToBase64String(new byte[256]),
        };
        foreach (var (field, value) in changes)
        {
            var json = JsonNode.Parse(envelope)!;
            json[field] = value;
            var result = CatalogSignature.Verify(CatalogBytes, JsonSerializer.SerializeToUtf8Bytes(json), keys, "prod", timeProvider: clock);
            Assert.That(result.Status, Is.EqualTo(CatalogSignatureStatus.InvalidSignature), field);
            Assert.That(result.Claims, Is.Null);
        }

        var stripped = JsonNode.Parse(envelope)!.AsObject();
        stripped.Remove("expiresAt");
        Assert.That(CatalogSignature.Verify(CatalogBytes, JsonSerializer.SerializeToUtf8Bytes(stripped), keys, "prod").Status,
            Is.EqualTo(CatalogSignatureStatus.InvalidSignature));
        Assert.That(CatalogSignature.Verify([.. CatalogBytes, 10], envelope, keys, "prod").Status,
            Is.EqualTo(CatalogSignatureStatus.InvalidSignature));
    }

    [Test]
    public void Verify_NoExpiryAndNoVersionFallback()
    {
        using var key = RSA.Create(2048);
        var keys = new Dictionary<string, RSA> { ["Key"] = key };
        var v1 = CatalogSignature.Sign(CatalogBytes, "Key", key);
        var v2 = CatalogSignature.Sign(CatalogBytes, "Key", key, "prod", long.MaxValue);
        var result = CatalogSignature.Verify(CatalogBytes, v2, keys, "prod", timeProvider: new TestClock(DateTimeOffset.MaxValue));
        Assert.That(result.IsValid, Is.True);
        Assert.That(result.Claims!.ExpiresAt, Is.Null);
        Assert.That(CatalogSignature.Verify(CatalogBytes, v1, keys).Claims, Is.Null);
        Assert.That(CatalogSignature.Verify(CatalogBytes, v1, keys, "prod").Status, Is.EqualTo(CatalogSignatureStatus.MalformedSignature));
        Assert.That(CatalogSignature.Verify(CatalogBytes, v2, keys).IsValid, Is.False);
        Assert.That(CatalogSignature.Verify(CatalogBytes, v2, new Dictionary<string, RSA> { ["key"] = key }, "prod").Status,
            Is.EqualTo(CatalogSignatureStatus.UnknownKey));

        var text = Encoding.UTF8.GetString(v2);
        foreach (var replacement in new[] { "", "\"revision\":0,", "\"revision\":1.5,", "\"revision\":1,\"revision\":2," })
            Malformed(text.Replace("\"revision\":9223372036854775807,", replacement));
        Malformed(text.Replace("\"schemaVersion\":2", "\"schemaVersion\":3"));
        Malformed(text.Replace("\"sourceId\":\"prod\",", ""));
        Malformed(text.Replace("prod", "Prod"));
        Malformed(text.Replace("prod", "prod/other"));
        Malformed(text.Replace("rsa-pss-sha256", "other"));
        Malformed(text.Replace("{", "{\"expiresAt\":null,"));
        Malformed(text.Replace("{", "{\"expiresAt\":\"2030-01-02T03:04:05+00:00\","));
        Malformed(text.Replace("{", "{\"extra\":1,"));

        void Malformed(string input)
            => Assert.That(CatalogSignature.Verify(CatalogBytes, Encoding.UTF8.GetBytes(input), keys, "prod").Status,
                Is.EqualTo(CatalogSignatureStatus.MalformedSignature));
    }

    [Test]
    public void Sign_ValidatesArguments()
    {
        using var key = RSA.Create(2048);
        Assert.Throws<ArgumentException>(() => CatalogSignature.Sign(CatalogBytes, "Key", key, "prod\n", 1));
        Assert.Throws<ArgumentException>(() => CatalogSignature.Sign(CatalogBytes, "sha256-wrong", key, "prod", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => CatalogSignature.Sign(CatalogBytes, "Key", key, "prod", 0));
    }
}
