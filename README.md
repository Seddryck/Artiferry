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

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for the development workflow and
[CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) for community expectations.
Report security issues using the process in [SECURITY.md](SECURITY.md).

## License

Artiferry is licensed under the [Apache License 2.0](LICENSE).
