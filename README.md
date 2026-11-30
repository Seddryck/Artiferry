# Artiferry

![Artiferry](docs/assets/images/artiferry-logo.png)

[![CI](https://github.com/Seddryck/Artiferry/actions/workflows/ci.yml/badge.svg)](https://github.com/Seddryck/Artiferry/actions/workflows/ci.yml)

Artiferry is a .NET library for installing and updating versioned ZIP artifacts.
It reads catalogs, verifies ZIPs fetched over HTTPS, OCI, or from disk, and
records installations by directory. It can also create HTTPS and offline
mirror bundles.

See the [catalog format](docs/catalog.md) and [example](docs/catalog-1.0.json).

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for the development workflow and
[CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) for community expectations.
Report security issues using the process in [SECURITY.md](SECURITY.md).

## License

Artiferry is licensed under the [Apache License 2.0](LICENSE).
