using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Artiferry.Core;

/// <summary>Signs and verifies detached Artiferry catalog signatures.</summary>
public static class CatalogSignature
{
    private const int MinimumKeySize = 2048;
    private const int MaximumKeySize = 8192;
    private const string Algorithm = "rsa-pss-sha256";
    private const string Timestamp = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";
    private static readonly JsonSerializerOptions Options = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Derives a portable key ID from the SHA-256 digest of the DER SubjectPublicKeyInfo.</summary>
    public static string DeriveKeyId(RSA publicKey)
    {
        ArgumentNullException.ThrowIfNull(publicKey);
        return "sha256-" + PublicKeyHash(publicKey);
    }

    public static byte[] Sign(ReadOnlySpan<byte> catalog, string keyId, RSA privateKey)
    {
        ValidateKey(keyId, privateKey);
        var signature = privateKey.SignHash(HashCatalog(catalog, keyId), HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1,
            algorithm = Algorithm,
            keyId,
            signature = Convert.ToBase64String(signature),
        });
    }

    /// <summary>Signs a source-bound v2 snapshot. The caller manages the revision.</summary>
    public static byte[] Sign(ReadOnlySpan<byte> catalog, string keyId, RSA privateKey, string sourceId,
        long revision, DateTimeOffset? expiresAt = null)
    {
        ValidateKey(keyId, privateKey);
        ValidateFingerprint(keyId, privateKey);
        sourceId = NormalizeSourceId(sourceId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(revision);
        var expiration = FormatExpiration(expiresAt);
        var digest = HashPayload(catalog, sourceId, keyId, revision, expiration);
        var signature = privateKey.SignHash(digest, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 2,
            algorithm = Algorithm,
            sourceId,
            keyId,
            revision,
            expiresAt = expiration,
            signature = Convert.ToBase64String(signature),
        }, Options);
    }

    public static CatalogSignatureVerification Verify(ReadOnlySpan<byte> catalog, ReadOnlyMemory<byte> detachedSignature,
        IReadOnlyDictionary<string, RSA> trustedPublicKeys)
        => VerifyCore(catalog, detachedSignature, trustedPublicKeys, null, 1, TimeProvider.System);

    /// <summary>Requires v2 and checks the expected publisher, inclusive revision floor and exclusive expiration.</summary>
    public static CatalogSignatureVerification Verify(ReadOnlySpan<byte> catalog, ReadOnlyMemory<byte> detachedSignature,
        IReadOnlyDictionary<string, RSA> trustedPublicKeys, string expectedSourceId, long minimumRevision = 1,
        TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minimumRevision);
        return VerifyCore(catalog, detachedSignature, trustedPublicKeys, NormalizeSourceId(expectedSourceId),
            minimumRevision, timeProvider ?? TimeProvider.System);
    }

    internal static string NormalizeSourceId(string sourceId)
        => IsIdentifier(sourceId) ? sourceId.ToLowerInvariant()
            : throw new ArgumentException("Supply a source ID with 1 to 128 ASCII letters, digits, periods, underscores, or hyphens.", nameof(sourceId));

    internal static void ValidateKey(string keyId, RSA key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!IsIdentifier(keyId))
            throw new ArgumentException("Supply a key ID with 1 to 128 ASCII letters, digits, periods, underscores, or hyphens.", nameof(keyId));
        if (key.KeySize is < MinimumKeySize or > MaximumKeySize)
            throw new ArgumentException("Supply an RSA key with 2048 to 8192 bits.", nameof(key));
    }

    internal static void ValidateFingerprint(string keyId, RSA key)
    {
        if (IsDerived(keyId) && keyId != DeriveKeyId(key))
            throw new ArgumentException("The fingerprint key ID does not match the supplied public key.", nameof(keyId));
    }

    internal static CatalogSignatureVerification Verify(ReadOnlySpan<byte> catalog, ReadOnlyMemory<byte> detachedSignature,
        IReadOnlyDictionary<string, byte[]> keys, CatalogHistory history)
    {
        if (!TryRead(detachedSignature, 2, out var envelope))
            return new(CatalogSignatureStatus.MalformedSignature);
        if (!keys.TryGetValue(envelope.KeyId, out var spki))
            return new(CatalogSignatureStatus.UnknownKey, envelope.KeyId);

        using var key = RSA.Create();
        key.ImportSubjectPublicKeyInfo(spki, out _);
        return VerifyEnvelope(catalog, envelope, key, history.SourceId, history.MinimumRevision, history.Clock);
    }

    private static bool IsDerived(string keyId) => keyId.StartsWith("sha256-", StringComparison.OrdinalIgnoreCase);

    private static string PublicKeyHash(RSA key)
        => Convert.ToHexString(SHA256.HashData(key.ExportSubjectPublicKeyInfo())).ToLowerInvariant();

    private static string? FormatExpiration(DateTimeOffset? expiresAt)
        => expiresAt?.UtcDateTime.ToString(Timestamp, CultureInfo.InvariantCulture);

    private static CatalogSignatureVerification VerifyCore(ReadOnlySpan<byte> catalog, ReadOnlyMemory<byte> detachedSignature,
        IReadOnlyDictionary<string, RSA> trustedPublicKeys, string? expectedSourceId, long minimumRevision, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(trustedPublicKeys);
        if (!TryRead(detachedSignature, expectedSourceId is null ? 1 : 2, out var envelope))
            return new(CatalogSignatureStatus.MalformedSignature);

        var keyId = envelope.KeyId;
        var key = trustedPublicKeys.FirstOrDefault(pair => pair.Key == keyId).Value;
        if (key is null)
            return new(CatalogSignatureStatus.UnknownKey, keyId);

        return VerifyEnvelope(catalog, envelope, key, expectedSourceId, minimumRevision, clock);
    }

    private static CatalogSignatureVerification VerifyEnvelope(ReadOnlySpan<byte> catalog, Envelope envelope, RSA key,
        string? expectedSourceId, long minimumRevision, TimeProvider clock)
    {
        var keyId = envelope.KeyId;
        var digest = expectedSourceId is null ? HashCatalog(catalog, keyId)
            : HashPayload(catalog, envelope.SourceId!, keyId, envelope.Revision, FormatExpiration(envelope.ExpiresAt));
        string keyHash;
        try
        {
            if (key.KeySize is < MinimumKeySize or > MaximumKeySize || envelope.Signature.Length != (key.KeySize + 7) / 8
                || !key.VerifyHash(digest, envelope.Signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
                return new(CatalogSignatureStatus.InvalidSignature, keyId);
            if (expectedSourceId is null)
                return new(CatalogSignatureStatus.Valid, keyId);

            keyHash = PublicKeyHash(key);
            if (IsDerived(keyId) && keyId != "sha256-" + keyHash)
                return new(CatalogSignatureStatus.InvalidSignature, keyId);
        }
        catch (CryptographicException)
        {
            return new(CatalogSignatureStatus.InvalidSignature, keyId);
        }

        if (envelope.SourceId != expectedSourceId)
            return new(CatalogSignatureStatus.SourceMismatch, keyId);
        if (envelope.Revision < minimumRevision)
            return new(CatalogSignatureStatus.RevisionTooLow, keyId);
        if (envelope.ExpiresAt is { } expiry && expiry <= clock.GetUtcNow())
            return new(CatalogSignatureStatus.Expired, keyId);

        return new(CatalogSignatureStatus.Valid, keyId)
        {
            Claims = new(expectedSourceId, keyId, "sha256:" + keyHash, envelope.Revision, envelope.ExpiresAt,
                "sha256:" + Convert.ToHexString(digest).ToLowerInvariant()),
        };
    }

    private static byte[] HashCatalog(ReadOnlySpan<byte> catalog, string keyId)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("Artiferry.CatalogSignature/v1\n"u8);
        hash.AppendData(Encoding.ASCII.GetBytes(keyId));
        hash.AppendData("\n"u8);
        hash.AppendData(catalog);
        return hash.GetHashAndReset();
    }

    private static byte[] HashPayload(ReadOnlySpan<byte> catalog, string sourceId, string keyId, long revision, string? expiration)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("Artiferry.CatalogSignature/v2\n"u8);
        hash.AppendData(Encoding.ASCII.GetBytes(FormattableString.Invariant($"{sourceId}\n{keyId}\n{revision}\n{expiration}\n")));
        hash.AppendData(catalog);
        return hash.GetHashAndReset();
    }

    private static bool IsIdentifier(string? value)
        => value is { Length: > 0 and <= 128 }
            && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-');

    private static bool TryRead(ReadOnlyMemory<byte> input, int requiredVersion, out Envelope envelope)
    {
        envelope = null!;
        if (input.Length is 0 or > 16384)
            return false;

        try
        {
            using var document = JsonDocument.Parse(input);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!fields.TryAdd(property.Name, property.Value))
                    return false;
            }

            if (!fields.TryGetValue("schemaVersion", out var schema)
                || schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var version) || version != requiredVersion
                || ReadString(fields, "algorithm") != Algorithm
                || ReadString(fields, "keyId") is not { } keyId || !IsIdentifier(keyId)
                || ReadString(fields, "signature") is not { Length: > 0 } encoded)
                return false;

            var bytes = Convert.FromBase64String(encoded);
            if (bytes.Length == 0 || !string.Equals(Convert.ToBase64String(bytes), encoded, StringComparison.Ordinal))
                return false;

            if (version == 1)
            {
                envelope = new(keyId, bytes);
                return fields.Count == 4;
            }

            var hasExpiry = fields.ContainsKey("expiresAt");
            if (fields.Count != (hasExpiry ? 7 : 6)
                || ReadString(fields, "sourceId") is not { } sourceId || !IsIdentifier(sourceId) || sourceId != sourceId.ToLowerInvariant()
                || !fields.TryGetValue("revision", out var revision) || revision.ValueKind != JsonValueKind.Number
                || !revision.TryGetInt64(out var number) || number <= 0)
                return false;

            var expiration = ReadString(fields, "expiresAt");
            DateTimeOffset? expiresAt = null;
            if (hasExpiry)
            {
                if (!DateTimeOffset.TryParseExact(expiration, Timestamp, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
                    || FormatExpiration(parsed) != expiration)
                    return false;
                expiresAt = parsed;
            }

            envelope = new(keyId, bytes, sourceId, number, expiresAt);
            return true;
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string? ReadString(Dictionary<string, JsonElement> fields, string name)
        => fields.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private sealed record Envelope(string KeyId, byte[] Signature, string? SourceId = null, long Revision = 0,
        DateTimeOffset? ExpiresAt = null);
}
