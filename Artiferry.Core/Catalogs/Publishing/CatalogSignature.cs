using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Artiferry.Core;

/// <summary>Signs and verifies version 1 detached Artiferry catalog signatures.</summary>
public static class CatalogSignature
{
    private const int MinimumKeySize = 2048;
    private const int MaximumKeySize = 8192;
    private const string Algorithm = "rsa-pss-sha256";

    public static byte[] Sign(ReadOnlySpan<byte> catalog, string keyId, RSA privateKey)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        if (!IsKeyId(keyId))
            throw new ArgumentException("Supply a key ID with 1 to 128 ASCII letters, digits, periods, underscores, or hyphens.", nameof(keyId));
        if (privateKey.KeySize is < MinimumKeySize or > MaximumKeySize)
            throw new ArgumentException("Supply an RSA key with 2048 to 8192 bits.", nameof(privateKey));

        var signature = privateKey.SignHash(HashCatalog(catalog, keyId), HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1,
            algorithm = Algorithm,
            keyId,
            signature = Convert.ToBase64String(signature),
        });
    }

    public static CatalogSignatureVerification Verify(ReadOnlySpan<byte> catalog, ReadOnlyMemory<byte> detachedSignature,
        IReadOnlyDictionary<string, RSA> trustedPublicKeys)
    {
        ArgumentNullException.ThrowIfNull(trustedPublicKeys);
        if (!TryRead(detachedSignature, out var keyId, out var signature))
            return new(CatalogSignatureStatus.MalformedSignature);

        RSA? key = null;
        foreach (var (id, candidate) in trustedPublicKeys)
        {
            if (string.Equals(id, keyId, StringComparison.Ordinal))
            {
                key = candidate;
                break;
            }
        }

        if (key is null)
            return new(CatalogSignatureStatus.UnknownKey, keyId);

        try
        {
            if (key.KeySize is >= MinimumKeySize and <= MaximumKeySize && signature.Length == (key.KeySize + 7) / 8
                && key.VerifyHash(HashCatalog(catalog, keyId), signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
                return new(CatalogSignatureStatus.Valid, keyId);
        }
        catch (CryptographicException)
        {
            return new(CatalogSignatureStatus.InvalidSignature, keyId);
        }

        return new(CatalogSignatureStatus.InvalidSignature, keyId);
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

    private static bool IsKeyId(string? keyId)
        => keyId is { Length: > 0 and <= 128 }
            && keyId.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-');

    private static bool TryRead(ReadOnlyMemory<byte> envelope, out string keyId, out byte[] signature)
    {
        keyId = string.Empty;
        signature = [];
        if (envelope.Length is 0 or > 16384)
            return false;

        try
        {
            using var document = JsonDocument.Parse(envelope);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!fields.TryAdd(property.Name, property.Value))
                    return false;
            }

            if (fields.Count != 4 || !fields.TryGetValue("schemaVersion", out var schema)
                || schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var version) || version != 1
                || ReadString(fields, "algorithm") != Algorithm
                || ReadString(fields, "keyId") is not { } parsedId || !IsKeyId(parsedId)
                || ReadString(fields, "signature") is not { Length: > 0 } encoded)
                return false;

            var bytes = Convert.FromBase64String(encoded);
            if (bytes.Length == 0 || !string.Equals(Convert.ToBase64String(bytes), encoded, StringComparison.Ordinal))
                return false;

            keyId = parsedId;
            signature = bytes;
            return true;
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string? ReadString(Dictionary<string, JsonElement> fields, string name)
        => fields.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
