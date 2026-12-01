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
