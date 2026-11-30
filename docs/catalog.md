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
