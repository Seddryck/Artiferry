# Detached catalog signatures

Use `CatalogSignature.Sign(catalogBytes, keyId, privateKey)` to create
a detached signature document as UTF-8 bytes. Use
`CatalogSignature.Verify(catalogBytes, signatureBytes, trustedPublicKeys)`
before passing the same catalog bytes to `CatalogReader.ReadAsync`.

The signature document contains exactly four fields.

| Field | Value |
| --- | --- |
| `schemaVersion` | Integer `1`. This is the detached signature format version. |
| `algorithm` | `rsa-pss-sha256`, using RSA-PSS with SHA-256, MGF1 with SHA-256, and a 32-byte salt. |
| `keyId` | Case-sensitive ASCII identifier of 1–128 characters drawn from letters, digits, period, underscore, and hyphen. |
| `signature` | RSA signature bytes encoded as padded standard Base64. |

The signed input is the ASCII prefix `Artiferry.CatalogSignature/v1\n`,
followed by the ASCII key ID, one LF byte, and the original catalog bytes.
The catalog is used verbatim, including its whitespace and line endings.
Use RSA keys between 2048 and 8192 bits. The caller owns the keys and
chooses which public key is trusted for each exact key ID.

Verification reports `Valid`, `MalformedSignature`, `UnknownKey`, or
`InvalidSignature`. The caller decides when a valid signature is required
and how to manage trust and catalog freshness. Verify and parse the same
snapshot of the catalog bytes.
