# Detached catalog signatures

## Source-bound signatures (v2)

Use the overloads with a source ID for new feeds. Both sides choose the same
stable publisher ID independently of URLs, mirrors and artifact source names.
For example, given the original `byte[] catalogBytes` and an RSA signing key,
the following signs and verifies one snapshot.

```csharp
var id = CatalogSignature.DeriveKeyId(signingKey);
var signature = CatalogSignature.Sign(catalogBytes, id, signingKey,
    "production", revision: 42, expiresAt: DateTimeOffset.UtcNow.AddDays(7));

// Provision this public key through a trusted channel on the consumer.
using var publicKey = RSA.Create();
publicKey.ImportSubjectPublicKeyInfo(signingKey.ExportSubjectPublicKeyInfo(), out _);
var keys = new Dictionary<string, RSA> { [id] = publicKey };
var result = CatalogSignature.Verify(catalogBytes, signature, keys,
    expectedSourceId: "production", minimumRevision: 42, timeProvider: TimeProvider.System);
if (result.Claims is not { } claims)
    throw new InvalidDataException($"Catalog signature failed ({result.Status}).");
Console.WriteLine($"{claims.SourceId} revision {claims.Revision} {claims.PayloadDigest}");
```

The UTF-8 JSON envelope is limited to 16 KiB. It uses the four fields below
with integer `schemaVersion` set to `2`, plus `sourceId`, `revision` and
optionally `expiresAt`. Duplicate, unknown, null and missing required fields
are invalid. Field order and JSON whitespace have no significance.

- IDs contain 1–128 ASCII letters, digits, periods, underscores or hyphens.
  Source IDs are lowercased at API boundaries and must be lowercase on the
  wire. Spaces are invalid. Key IDs are ordinal and case-sensitive. The
  `sha256-` prefix is reserved in v2 for the lowercase hex SHA-256 of DER
  SubjectPublicKeyInfo, as returned by `DeriveKeyId` with that prefix.
- Revisions are integers from 1 through 9223372036854775807. The configured
  minimum is inclusive. Expiration uses UTC with seven fractional digits,
  e.g. `2030-01-02T03:04:05.0000123Z`. The signer converts offsets to UTC.
  A snapshot expires exactly at this instant. Omit the field for no expiry.
- Sign the SHA-256 of the ASCII header
  `Artiferry.CatalogSignature/v2\n{sourceId}\n{keyId}\n{revision}\n{expiresAt}\n`
  immediately followed by the unmodified catalog bytes. Each `\n` is one LF.
  Use invariant decimal with no leading zeroes and an empty final line for
  absent expiration. `PayloadDigest` is this same hash, independent of RSA-PSS
  randomness. Digests and public key fingerprints use `sha256:` and lowercase hex.

Verification checks the signature before reporting `SourceMismatch`,
`RevisionTooLow` or `Expired`. Only a successful v2 check returns claims.
The low-level functions keep no revision state. To migrate, distribute
the new source ID, keys and minimum revision, publish a v2 envelope alongside
v1 at a distinct location, then switch consumers to the v2 overload. Each
overload accepts only its own version. Never retry a failed v2 check as v1.

## Publishing with durable revisions

```csharp
var publisher = new CatalogPublisher("production", signingKey, publisherStateDirectory);
var expiry = DateTimeOffset.UtcNow.AddDays(7);
var publication = await publisher.SignAsync(catalogBytes, expiry);
await File.WriteAllBytesAsync("catalog.json.sig", publication.Signature);

// Alternatively, stage and publish the connector ZIPs, catalog and signature together.
var snapshot = await new ConnectorCatalogBuilder()
    .BuildSignedAsync(inputDirectory, outputDirectory, publisher, expiry);
Console.WriteLine(snapshot.Publication!.Revision);
```

The caller owns the RSA key. The default key ID is derived from its public
key. Pass an explicit `keyId` for an alias. Each source starts at 1. The
publisher takes an exclusive file lock, reads the previous reservation,
flushes and atomically replaces the record, then releases the lock before
signing. Revisions follow reservation order even if builds finish out of
order. Cancellation, signing or publication failures can leave gaps.
Rotation and clock changes do not affect the counter. Corruption or overflow
stops publication. State contains no key material.

All CI jobs for a feed must use one persistent directory with working
cross-process locks and atomic same-directory renames. Keep it outside the
published snapshot, restrict writes to the publisher and preserve the latest
state across builds, including failures. Independent stores, parallel copies
of a CI cache or a stale restore can reuse revisions. Serialize deployment
or check the deployed revision before replacing a newer snapshot.

## Consumer history

After verification, pass the returned `VerifiedCatalogClaims` to a
`CatalogHistory` for that source. `CheckAsync` reads without writing.
Parse and validate the same bytes and check any other candidate feeds
before calling `AcceptAsync`. Discard rejected candidates. Acceptance
locks the source and checks the current history, minimum revision and
expiration again. A competing writer can invalidate a prior check.

```csharp
var history = new CatalogHistory("production", consumerStateDirectory, minimumRevision: 42);
await history.CheckAsync(claims);
var catalog = await Catalog.OpenAsync(catalogBytes, baseDirectory: snapshotDirectory);
ValidateForHost(catalog);
await history.AcceptAsync(claims);
```

History remembers the highest accepted revision and its payload digest
across restarts and key rotation. Re-signing the identical payload with
the same key ID is idempotent. Changing a claim, including the key ID or
expiry, requires a new revision. Consumer records are independent of
publisher reservations. Use durable storage with the same lock and rename
guarantees. Protect the directory from deletion, rollback and unauthorized
writes. Its checksum detects accidental damage only. Restore corrupt or
inaccessible state from a trusted current backup before retrying.

On first use, or after state loss, a valid older snapshot can satisfy the
policy. Provision a known recent minimum revision independently and keep
the consumer clock accurate. The default minimum of 1 provides no extra
first-use protection.

## Original signatures (v1)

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
