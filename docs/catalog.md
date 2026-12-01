# Catalog 1.0

The [example catalog](catalog-1.0.json) publishes one artifact version through
HTTPS ZIP and OCI. Its hosts and digests are illustrative.

- Set `schemaVersion` to the string `"1.0"`.
- Define named `sources` with a `type`, `base`, and `template`. An optional
  `defaultSource` selects one by name.
- Each item in `artifacts` has an `artifact` ID, a `version`, and `digests`.
  Each ID and version pair is unique. Optional `metadata` is an object with
  consumer-specific data.
- `digests.archive` is the SHA-256 digest of the ZIP bytes and is shared
  across sources. An artifact offered via OCI has a `digests.manifest` value
  for the OCI manifest. Digests use `sha256:` followed by 64 hex digits.
- Use `{id}` for the artifact ID, `{version}` for its version, and
  `{manifestDigest}` for the complete OCI digest including `sha256:`.

An offline catalog can use a `file-zip` source with a base such as
`./archives` and a template such as `{id}-{version}.zip`. Relative bases
are resolved against the directory of the catalog file.


## Host requirements

An artifact entry can declare an optional requirements array, expressed as
`requires` in catalog 1.0. Entries without requirements are eligible on any
host. All declared requirements must pass.

- `dotnet-assembly` matches an assembly simple name and CLR assembly version
  against a NuGet version range. For example, `[2.0.0,3.0.0)` includes 2.0.0
  and excludes 3.0.0.
- `dotnet-tfm` and `dotnet-rid` use `anyOf` lists. The host target framework
  or runtime identifier must match one of the corresponding strings exactly.

Supply the target framework, runtime identifier, and available assembly
identities through `ArtifactHostContext`. Use `ArtifactCompatibility.Evaluate`
to check an entry before fetching it, or pass the host context to
`ArtifactUpdater`. Automatic planning chooses the newest compatible stable
version and exposes skipped versions in `UpdatePlan.RejectedCandidates`.
An incompatible explicit version raises `ArtifactCompatibilityException`.
Entries with requirements need a host context to be eligible.

## Reading catalog bytes

When the caller already has a catalog snapshot, pass its bytes or open
stream to `CatalogReader.ReadAsync` or `InspectAsync`. A supplied stream
is read from its current position and remains open. Pass `baseDirectory`
for relative `file-zip` sources and `expectedSha256` to verify a pinned
digest. For authenticity checks, see [detached catalog signatures](catalog-signatures.md).

## OCI downloads

An OCI manifest must contain exactly one layer. The layer must use the
`application/zip` media type and declare the catalog's archive digest.
Artiferry checks the pinned manifest and the layer descriptor before requesting
the blob, then verifies the downloaded archive digest.

Configure credentials with `OciRegistryClient` and pass it to
`ArtifactFetcher`. Credentials are scoped to the registry's HTTPS scheme,
host, and effective port. Artiferry rejects authentication challenges pointing
to another origin and follows off-origin HTTPS download redirects anonymously.
The constructor accepting the ORAS SDK's concrete authenticated `Client`
adapts its credential and access token providers to Artiferry's transport.
Applications using a custom ORAS `IClient` should migrate to
`OciRegistryClient`.

### Custom OCI manifest validation

Register application-specific checks on the fetcher. Each receives the
complete read-only manifest JSON after digest verification and before any
request for the archive blob.

```csharp
var fetcher = new ArtifactFetcher(source, new OciRegistryClient())
    .AddOciManifestValidation(
        manifest => manifest.TryGetProperty("artifactType", out var type)
            && type.ValueKind == JsonValueKind.String
            && type.GetString() == "application/vnd.duburl.connector.v1",
        "artifact-type",
        "Expected a DubUrl connector pack.");
```

Use the `OciManifestValidation` overload for asynchronous checks or to report
multiple violations, including checks on nested extension fields. A failed
check throws `ArtifactValidationException` with the reported codes and
messages. The ZIP blob is requested only if all checks pass.

## Building a signed connector snapshot

`ConnectorCatalogBuilder` packages the top-level `.zip` files in a directory
into a new snapshot. It uses the DubUrl connector pack convention of a root
`provider-pack.json` in each ZIP.

```csharp
var builder = new ConnectorCatalogBuilder();
var snapshot = await builder.BuildAsync(
    inputDirectory, outputDirectory, signingKey, "publisher-2026", cancellationToken);
```

Pass a caller-owned RSA private key and a key ID accepted by
[the detached signature format](catalog-signatures.md). The output contains
`catalog.json`, `catalog.json.sig`, and `archives/{id}/{version}.zip`. The catalog
uses a relative `file-zip` source, so the snapshot can be moved as a unit.

| Connector manifest field | Catalog mapping |
| --- | --- |
| `provider` and `version` | `artifact` and `version`. Versions of one provider can appear together. |
| `dubUrlApiRange` | `dotnet-assembly` requirement for `DubUrl.Core`. A plain version is exact and `*` omits this requirement. |
| `targetFrameworks` and `runtimeIdentifiers` | Lowercase `dotnet-tfm` and `dotnet-rid` choices. An empty RID list omits the RID requirement. |
| Manifest properties | Copied into `metadata`, omitting `downloadUri`, `sha256`, and `catalogProvenance`. |
| Staged ZIP bytes | SHA-256 digest in `digests.archive`. |

The builder checks ZIP entry paths and contents and verifies that `assembly`,
`driverAssembly` (defaulting to `<driver>.dll`), and all
`implementationAssemblies` name files in the archive. Duplicate provider and
version paths are rejected, including case-only collisions. An existing output
path is rejected. Artiferry publishes the directory after validating all ZIPs
and signing the catalog, so a failed or canceled build leaves the requested
snapshot path unpublished.

To consume the snapshot, verify the signature against the catalog bytes and a
trusted key, then pass the same bytes and the snapshot directory to
`CatalogReader.ReadAsync`. Resolve an artifact's local source and pass it to
`ArtifactFetcher` to verify its ZIP against the catalog digest.
