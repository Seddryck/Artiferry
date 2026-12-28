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

## Opening a catalog

Pass a `CatalogSource` to `Catalog.OpenAsync`. Use `CatalogSource.FromFile`
for a local file, `CatalogSource.FromHttps` for an HTTPS address, or
`CatalogSource.FromEmbeddedResource` for an assembly resource.

To select a trust policy per publisher, use `CatalogReader.OpenAsync`
or check candidates with `CatalogReader.CheckAsync` before accepting them.
See [opening a signed catalog](catalog-signatures.md#opening-a-signed-catalog)
for pinned, signed and explicitly unsigned feeds.

## Reading catalog bytes

After authenticating a snapshot, pass the same `ReadOnlyMemory<byte>` or
`Stream` to `Catalog.OpenAsync`. Supply `baseDirectory` for relative
`file-zip` sources and optionally pass a pinned digest as 64 hex digits.

```csharp
var catalog = await Catalog.OpenAsync(trustedBytes, expectedSha256: pinnedDigest,
    baseDirectory: snapshotDirectory, cancellationToken: cancellationToken);
var entry = catalog.GetArtifact("sales-schema", "1.0");
var declared = catalog.Sources.TryGetValue("oci", out var kind);
var available = entry.Sources.Any(source => source.Name == "oci");
var declaredDefault = catalog.DefaultSource;
```

`Catalog.Sources` maps every declared name to its `ArtifactSourceKind`.
An OCI source can be declared but unavailable to an entry that lacks a
manifest digest. `Catalog.DefaultSource` is null when the publisher omitted
`defaultSource`, even when `entry.GetSource()` can select a sole source.

The stream overload reads from the current position and leaves the stream
open, including on failure or cancellation. These overloads use the same
checks as `CatalogReader.ReadAsync`. Use `CatalogReader.InspectAsync` for
diagnostics without opening the catalog. For authenticity checks, see
[detached catalog signatures](catalog-signatures.md).

## Installing an artifact

```csharp
var catalog = await Catalog.OpenAsync(CatalogSource.FromFile(catalogPath));
var latest = await catalog.Artifact(artifactId).InstallAsync(latestDirectory);
var exact = await catalog.Artifact(artifactId, "2.4.0").InstallAsync(exactDirectory);
```

Omit the version to install the newest compatible stable version. Supply a
version to install that exact catalog entry, including a prerelease. A missing
or incompatible exact version fails. Use the named `hostContext` argument
to evaluate versions that declare host requirements.

Use `WithVersionRange` to install the newest compatible stable release
within a NuGet interval.

```csharp
var receipt = await catalog.Artifact("postgresql")
    .WithVersionRange("[2.0.0,3.0.0)")
    .InstallAsync(directory, inventory);
```

Square brackets include a bound and parentheses exclude it. This interval
includes 2.0.0 and excludes 3.0.0. Use `(2.0.0,3.0.0]` for the opposite
bounds or `[2.4.1]` for a single version. The range constrains the artifact
version independently of any host assembly requirements. Malformed ranges
fail when configured. If no compatible stable version qualifies, the install
fails before downloading or changing the destination.

Both forms use the catalog's `defaultSource` to locate the archive. If no
default is declared, a single available source is used. To override this, use
`FromSource(name)` with a name from the catalog's `sources`. If that source
is unavailable for the selected version, the request fails. By default the
destination must be new.

To record the receipt automatically, pass a local inventory to the install.

```csharp
var inventory = await Inventory.OpenAsync(inventoryPath);
var receipt = await catalog.Artifact(artifactId).InstallAsync(destinationDirectory, inventory);
```

Opening validates any existing receipts. A missing file starts as an empty
inventory and is created when receipts are first recorded. Use
`Inventory.OpenAsync<TMetadata>(inventoryPath)` to read receipts with your
application's metadata type.

Register package checks with `AddValidation`. Each callback receives the
archive's files and a cancellation token. Return an empty list to accept
the package or return `ArtifactViolation` entries to reject it.

```csharp
var request = catalog.Artifact(artifactId).AddValidation(ValidatePackage);
var receipt = await request.InstallAsync(destinationDirectory, inventory);
```

Call `request.ValidateAsync()` to run the archive checks and callbacks
without installing.

File and OCI manifest checks run in registration order using the callbacks
captured for the operation. Cancelling the caller's token stops validation
and discards any findings. If a callback throws while that token is still
active, even if its own timeout throws `OperationCanceledException`, Artiferry
records a `validation-error` and continues. Corrupt ZIP entries still raise
`ArtifactArchiveException` immediately. A failed or cancelled check preserves
the existing installation and receipt.

### Reinstalling a pinned version with a receipt

Use `ReplaceExisting()` to opt into replacing an existing installation.
For example, given an application record
`ConnectorMetadata(bool Active, string Provenance) : IArtifactMetadata`
and a caller-owned `HttpClient` named `httpClient`, use one request to
download, validate, replace and record the selected version.

```csharp
var inventory = await Inventory.OpenAsync<ConnectorMetadata>(inventoryPath);
var receipt = await catalog.Artifact(artifactId, "2.4.0")
    .FromSource("releases")
    .WithHttpClient(httpClient)
    .WithReceiptMetadata(new ConnectorMetadata(true, "approved"))
    .ReplaceExisting()
    .AddValidation(ValidatePackage)
    .InstallAsync(destinationDirectory, inventory, cancellationToken);
```

These options apply only to this request. The client requires an HTTPS ZIP
source and stays open for the caller. Both `ValidateAsync` and `InstallAsync`
use it and verify the archive digest. Each operation fetches the archive
once. Without an inventory the returned receipt still includes the metadata.

Before promotion, a failed check or cancellation leaves the old files and
receipt intact. After promotion Artiferry finishes the inventory write even
if cancellation arrives. If the write fails, retry recording the receipt
from `InventoryUpdateException.Receipt`, which includes the metadata.

## Uninstalling an artifact

Select an installed artifact through the inventory. An optional version
matches an exact receipt version.

```csharp
var inventory = await Inventory.OpenAsync(inventoryPath);
var removed = await inventory.Artifact(artifactId).UninstallAsync();
```

If several installations match, pass the destination directory. The operation
returns `false` when no receipt matches the ID, version, and destination you supply.

```csharp
var removed = await inventory.Artifact(artifactId, "2.4.0").UninstallAsync(destinationDirectory);
```

## Updating an artifact

Select an installation through the inventory and pass the catalog to update it
in place. By default, the updater installs the newest compatible stable version
newer than the installed version. If no update is available, it returns the
current receipt.

```csharp
var receipt = await inventory.Artifact(artifactId).UpdateAsync(catalog);
```

For both direct and fluent updates, an omitted, null or empty `targetVersion`
selects the newest compatible stable upgrade. Whitespace-only targets raise
`ArgumentException`. An explicit version selects that exact entry, including
a prerelease. Selecting the installed version leaves it unchanged.

The version in
`inventory.Artifact(artifactId, installedVersion)` filters the installed
version. Pass `destinationDirectory` if several installations match, or
`hostContext` to evaluate artifacts that declare host requirements.

```csharp
var receipt = await inventory.Artifact(artifactId).UpdateAsync(
    catalog, targetVersion: "2.4.0", destinationDirectory: destinationDirectory);
```

Use `PlanAsync` with the same arguments to preview the update. Inspect
`HasUpdate`, `Target`, and `RejectedCandidates` on the returned plan.

```csharp
var plan = await inventory.Artifact(artifactId).PlanAsync(
    catalog, targetVersion: "2.4.0", destinationDirectory: destinationDirectory);
```

Use the same archive source and OCI options as for install. Planning selects
the catalog source without contacting the registry or running manifest checks.
Applying the plan uses the OCI client and checks configured when it was created.

```csharp
var request = inventory.Artifact(artifactId)
    .FromSource("oci")
    .WithOciRegistryClient(new OciRegistryClient(credentials))
    .AddOciManifestValidation(ValidateManifest);

var plan = await request.PlanAsync(catalog);
var receipt = await new ArtifactUpdater(catalog, inventory).ApplyAsync(plan);
```

Use `request.UpdateAsync(catalog)` to update directly with the same options.

### Limiting updates

The version passed to `inventory.Artifact` identifies the installed receipt.
`WithVersionRange` limits the target. `WithUpdatePolicy` limits how far the
target can move from the installed version. Both options belong to the
request and apply equally to planning and updating.

```csharp
var request = inventory.Artifact("postgresql", "2.4.1")
    .WithVersionRange("[2.4.0,2.9.0)")
    .WithUpdatePolicy(UpdatePolicy.Minor);
var plan = await request.PlanAsync(catalog);
var receipt = await request.UpdateAsync(catalog);
```

For an installed 2.4.1 with compatible releases 2.4.9, 2.9.0 and 3.2.0,
the policies alone produce these results.

| Policy | Automatic candidates | Result |
| --- | --- | --- |
| `Pinned` | None | Keep 2.4.1 |
| `Patch` | Same major and minor | 2.4.9 |
| `Minor` | Same major | 2.9.0 |
| `Major` (default) | Any newer compatible stable version | 3.2.0 |

The example combines Minor with a range excluding 2.9.0, so it selects
2.4.9. Patch with `[2.5.0,3.0.0)` yields no target. Automatic selection
never downgrades or chooses prereleases. When no newer release qualifies,
the plan has no target and applying it leaves the files and receipt intact.

Explicit targets can select a prerelease or a downgrade within the configured
range and policy. Pinned permits only the installed version. A conflicting
explicit target raises an error before any download. Artiferry never
substitutes another release for an explicit target.

## OCI downloads

An OCI manifest must contain exactly one layer. The layer must use the
`application/zip` media type and declare the catalog's archive digest.
Artiferry checks the pinned manifest and the layer descriptor before requesting
the blob, then verifies the downloaded archive digest.

Configure credentials with `OciRegistryClient` and pass it to the fluent
installer with `WithOciRegistryClient`. The client can also be passed directly
to `ArtifactFetcher`. Credentials are scoped to the registry's HTTPS scheme,
host, and effective port. Artiferry rejects authentication challenges pointing
to another origin and follows off-origin HTTPS download redirects anonymously.
The constructor accepting the ORAS SDK's concrete authenticated `Client`
adapts its credential and access token providers to Artiferry's transport.
Applications using a custom ORAS `IClient` should migrate to
`OciRegistryClient`.

### Custom OCI manifest validation

Register application-specific checks on the fluent install request or on the
fetcher. Each receives the
complete read-only manifest JSON after digest verification and before any
request for the archive blob.

```csharp
var receipt = await catalog.Artifact(artifactId)
    .FromSource("oci")
    .WithOciRegistryClient(new OciRegistryClient(credentials))
    .AddOciManifestValidation(
        manifest => manifest.TryGetProperty("artifactType", out var type)
            && type.ValueKind == JsonValueKind.String
            && type.GetString() == "application/vnd.duburl.connector.v1",
        "artifact-type",
        "Expected a DubUrl connector pack.")
    .InstallAsync(destinationDirectory, inventory);
```

Use the `OciManifestValidation` overload for asynchronous checks or to report
multiple violations, including checks on nested extension fields. A failed
check throws `ArtifactValidationException` with the reported codes and
messages. The ZIP blob is requested only if all checks pass.

## Mirroring a catalog

Use `catalog.Mirror()` to copy every version. Pass an artifact ID to select
all its versions, pass an ID and version for an exact match, or pass a list of
`MirrorSelection` pairs. `FromSource(name)` selects a named upstream archive
source for entries without an override. If omitted, Artiferry uses the catalog
default or the sole available source per entry when there is no default.
Every selected entry must have a resolvable source before any archive is
downloaded.

```csharp
var catalog = await Catalog.OpenAsync(CatalogSource.FromFile(upstreamPath));
var offline = await catalog.Mirror()
    .WithCatalogLocation(CatalogSource.FromFile(Path.Combine(outputDirectory, "catalog.json")))
    .CreateAsync();

var hosted = await catalog.Mirror("sales-schema", "1.1")
    .FromSource("oci")
    .WithCatalogLocation(CatalogSource.FromHttps(new Uri("https://mirror.example/releases/connectors.json")))
    .WriteTo(hostedOutputDirectory)
    .CreateAsync();
```

An offline catalog reads from the `archives` directory next to it. Use
`WriteTo(outputDirectory)` alone to create an offline `catalog.json`. For an
HTTPS catalog, `WriteTo` supplies the local output directory. In the example,
publish its contents under `https://mirror.example/releases/` so clients can
fetch the ZIPs from that URL's `archives/` directory. The mirror destination
must be new. It becomes visible after the complete bundle is validated and
written.

Choose a portable catalog filename for both file and HTTPS locations.
Artiferry validates the final filename, decoding URL escapes for HTTPS.
It rejects empty names, path separators, invalid filename characters,
trailing dots or spaces, and the directory name `archives`. Windows device
names such as `NUL.json`, `con` and `LPT9.backup.json` are reserved on every
platform. Names such as `console.json` and `COM10.json` are valid.

### Choosing which metadata to publish

By default a mirror copies each entry's metadata. Use
`WithMetadataProjection` to return a JSON object for each selected
`ArtifactEntry`, or return `null` to leave metadata out. For example, this
mirror keeps the entire nested `extensions` object and drops other fields,
including `downloadUri` and `catalogProvenance`.

```csharp
var result = await catalog.Mirror()
    .WithMetadataProjection(entry =>
    {
        if (entry.Metadata is not { } metadata ||
            !metadata.TryGetProperty("extensions", out var extensions))
            return null;

        return JsonSerializer.SerializeToElement(new { extensions });
    })
    .WriteTo(outputDirectory)
    .CreateAsync();
```

The callback can inspect `entry.Artifact` and `entry.Version`. It runs before
downloads and works with `WithFetcherFactory`. The original catalog, archive
digests and requirements stay unchanged. Artiferry publishes the filtered
catalog together with the verified archives in one operation.

### Using a resolved download URL

If a release service returns a download URL for one version, set that
selection's `Source`. The other selections keep their usual source resolution.

```csharp
var entry = catalog.GetArtifact("sales-schema", "1.0");
var download = ArtifactSource.HttpsZip(entry.Artifact, entry.Version, entry.ArchiveDigest,
    new Uri("https://upstream.example/download?asset=123"));
var result = await catalog.Mirror([
    new("sales-schema", "1.0") { Source = download },
    new("sales-schema", "1.1"),
]).WriteTo(outputDirectory).CreateAsync();
```

The URL must be absolute and use HTTPS. Artiferry checks all artifact IDs,
versions and SHA-256 digests against the catalog before fetching. It sends
the query string to the download server, verifies the downloaded bytes and
writes only mirror locations into the new source definitions.

The same selections work with `ArtifactMirror.CreateAsync`. To supply a custom
client on a fluent request, use `WithFetcherFactory` and construct each
`ArtifactFetcher` with the exact source passed to the factory. An explicit
`WithOciRegistryClient` handles OCI sources directly.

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
