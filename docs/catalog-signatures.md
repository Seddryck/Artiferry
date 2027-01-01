# Detached catalog signatures

## Opening a signed catalog

Use one `CatalogTrustPolicy` per publisher. This example starts with an
existing catalog and its archives, a publisher's RSA signing key and a
public key provisioned independently on the consumer. It uses the artifact
from the [example catalog](catalog-1.0.json). Use real archives and digests
for installation.

```csharp
using Artiferry.Core;
using System.Security.Cryptography;

// Publisher
var publisher = new CatalogPublisher("partners", signingKey, publisherStateDirectory);
var bytes = await File.ReadAllBytesAsync(catalogPath);
var publication = await publisher.SignAsync(bytes, DateTimeOffset.UtcNow.AddDays(7));
await File.WriteAllBytesAsync(catalogPath + ".sig", publication.Signature);

// Consumer
var keys = new Dictionary<string, RSA>
{
    [CatalogSignature.DeriveKeyId(trustedPublicKey)] = trustedPublicKey,
};
var policy = CatalogTrustPolicy.Signed("partners", CatalogSource.FromFile(catalogPath + ".sig"),
    keys, consumerStateDirectory, minimumRevision: 1);
var reader = new CatalogReader();
var candidate = await reader.CheckAsync(CatalogSource.FromFile(catalogPath), policy);
if (!candidate.Catalog.TryGetArtifact("sales-schema", "1.0", out _))
    throw new InvalidDataException("Required artifact missing.");

var accepted = await candidate.AcceptAsync();
var inventory = await Inventory.OpenAsync<CatalogProvenance>(inventoryPath);
var receipt = await accepted.Catalog.Artifact("sales-schema", "1.0")
    .WithReceiptMetadata(accepted.Provenance)
    .InstallAsync(destinationDirectory, inventory);
```

`CheckAsync` fetches the catalog once, verifies and parses those same bytes
and leaves history unchanged. Check all candidate feeds and resolve host
conflicts before accepting any. Each `AcceptAsync` commits one source
independently. There is no transaction spanning feeds. A host without
additional checks can use `await reader.OpenAsync(source, policy)`.
Files, HTTPS, embedded resources and private copies made by
`CatalogSource.FromBytes` work as catalog and signature inputs.

| Policy | Required evidence |
| --- | --- |
| `CatalogTrustPolicy.Signed(...)` | A v2 signature from this source's allowed keys and a snapshot that passes history checks. |
| `CatalogTrustPolicy.PinnedSha256("partners", pin)` | The exact SHA-256 of the catalog, given as 64 hex digits. |
| `CatalogTrustPolicy.Unsigned("local")` | Explicit opt-in to unauthenticated input. Only catalog format checks apply. |

Supply unpinned locations when setting a policy. A matching existing
catalog pin is also allowed with the pinned policy. Conflicting settings
fail before fetching. A missing signature, verification failure or
unavailable history stops the signed operation. Never retry under a weaker
policy. Existing `Catalog.OpenAsync` and `CatalogReader.ReadAsync` retain
their original behavior.

During rotation, include both public keys under distinct IDs in this
feed's dictionary, publish the next revision with the new key, then remove
the old key in the next policy. Policies capture the public keys at
construction. Recreate the policy when trust changes. Each fingerprint ID
must match the actual public key.

`CatalogProvenance` records publisher ID, trust mode and SHA-256 of the
original catalog bytes. Signed snapshots also record verified key ID, key
fingerprint, revision and expiry if provided. The publisher ID is separate
from the artifact download source stored in `receipt.Source`. Hosts can
also include provenance in their own `IArtifactMetadata` type.

When a newer snapshot has been accepted, attach its provenance to the update
so the new version and its publisher information are recorded together.

```csharp
var updated = await inventory.Artifact("sales-schema")
    .WithReceiptMetadata(accepted.Provenance)
    .UpdateAsync(accepted.Catalog, destinationDirectory: destinationDirectory);
```

For a separate preview and apply step, the request's `PlanAsync` captures the
metadata. You can also attach it to a copy of an existing plan before applying.

```csharp
var updater = new ArtifactUpdater(accepted.Catalog, inventory);
var plan = await updater.PlanAsync(destinationDirectory);
var updated = await updater.ApplyAsync(plan.WithReceiptMetadata(accepted.Provenance));
```

Omitting metadata preserves the previous receipt metadata. If the version
doesn't change, the update leaves the receipt untouched even when you supply
new metadata.

## Combining catalogs

Use an independent policy for each feed. Here `policy` is the signed policy
above and the optional internal catalog has an independently configured pin.

```csharp
var combined = await reader.OpenCompositeAsync([
    new CatalogFeed(CatalogSource.FromFile(catalogPath), policy),
    new CatalogFeed(CatalogSource.FromFile(internalPath),
        CatalogTrustPolicy.PinnedSha256("internal", internalPin), Optional: true),
]);

foreach (var sourceId in combined.UnavailableSources)
    Console.WriteLine($"Unavailable catalog {sourceId}");

var publisher = combined.GetPublisher("sales-schema");
var receipt = await combined.Artifact("sales-schema")
    .WithReceiptMetadata(publisher.Provenance)
    .InstallAsync(destinationDirectory, inventory);
```

Enumerate `combined.Artifacts` for the selected versions. The publisher's
original catalog resolves its own source names and relative paths. For an
update, use that publisher's catalog and check the recorded publisher ID
against the selected one if your application requires continuity.

An artifact ID belongs to one publisher across all versions. Matching is
ordinal and case-sensitive. Duplicate ownership fails by default. To choose
explicitly, pass `resolveConflict: (id, publishers) => publishers.Single(p => p.SourceId == "partners").SourceId`.
Only the selected publisher's versions appear. A `validate` callback can
reject additional conflicts such as duplicate aliases by throwing before
any history advances. Use the listing for installation only after the method
returns successfully.

Optional feeds that fail to load or verify are omitted. Configuration
errors, cancellation and acceptance failures stop the operation. After
validation, each checked feed commits its own history in input order,
including feeds that lost a conflict. An acceptance failure can leave
earlier commits in place.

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
