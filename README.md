# Artiferry

![Artiferry](docs/assets/images/artiferry-logo.png)

[![CI](https://github.com/Seddryck/Artiferry/actions/workflows/ci.yml/badge.svg)](https://github.com/Seddryck/Artiferry/actions/workflows/ci.yml)

Artiferry is a .NET library for installing and updating versioned ZIP artifacts.
It reads catalogs, verifies ZIPs fetched over HTTPS, OCI, or from disk, and
records installations by directory. It can also create HTTPS and offline
mirror bundles.

The `artiferry apply` command reproduces installations from a copy of an
inventory. See [applying a lock file](docs/apply.md), the
[catalog format](docs/catalog.md) and the [example](docs/catalog-1.0.json).
To sign a feed, reject stale revisions and record installation provenance,
see [opening a signed catalog](docs/catalog-signatures.md#opening-a-signed-catalog).

## Inspect installed artifacts

Use `inventory.InspectAsync(directory)` to check a single installation.
An untracked directory returns null. A tracked directory that disappeared
returns a result with status `Missing`. To inspect one inventory snapshot
in receipt order, supply an optional host check to `InspectAllAsync`.

```csharp
var inventory = await Inventory.OpenAsync(inventoryPath);
var results = await inventory.InspectAllAsync((receipt, files, token) =>
{
    IReadOnlyList<ArtifactViolation> issues = files.Any(file => file.Name == "manifest.json")
        ? []
        : [new("missing-manifest", "Missing manifest", "manifest.json")];
    return ValueTask.FromResult(issues);
});
foreach (var result in results)
    Console.WriteLine($"{result.Receipt.Artifact} {result.Status}");
```

Checks can read typed receipt metadata and open files by their relative,
slash-separated names. Dispose streams inside the callback. A directory
that can be enumerated and passes the supplied checks is `Healthy`. Use a
callback for content and integrity checks. A file in place of the directory
or a validation failure is `Invalid`. Enumeration errors and symbolic links
or reparse points at or inside the installation are `Unreadable`.

Inspection leaves the installation and inventory unchanged. It takes no
write lock. Use trusted inventory paths and avoid concurrent directory
changes during inspection.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for the development workflow and
[CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) for community expectations.
Report security issues using the process in [SECURITY.md](SECURITY.md).

## License

Artiferry is licensed under the [Apache License 2.0](LICENSE).
