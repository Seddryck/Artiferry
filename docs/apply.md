# Apply an inventory snapshot

Copy a working machine's `inventory.json` to `inventory.lock.json`. Use a
trusted snapshot and catalog. The snapshot specifies absolute destination
directories and authorizes replacing installations managed at those paths.
The target machine needs the same directory layout.

## Run the command

With the .NET SDK, build the tool from this checkout and install it into a
local directory. These PowerShell commands use the project's package version.

```powershell
dotnet pack Artiferry.Cli/Artiferry.Cli.csproj -c Release -o ./artifacts/tool-packages
dotnet tool install Artiferry.Cli --source ./artifacts/tool-packages --tool-path ./artifacts/tools
./artifacts/tools/artiferry apply --lock ./inventory.lock.json --catalog ./catalog.json --inventory ./inventory.json
```

With the tool on your PATH, a profile can use any filename.

```sh
artiferry apply --lock ./profiles/ci.lock.json --catalog ./catalog.json --inventory ./inventory.json
```

The lock file is the original receipt array, with no wrapper or new fields.

```json
[
  {
    "artifact": "postgresql",
    "version": "2.4.1",
    "source": "releases",
    "directory": "C:\\Connectors\\postgresql",
    "metadata": { "active": true }
  }
]
```

## What changes

- Keep the snapshot separate from the live inventory. Artiferry requires a
  readable snapshot and validates all receipts, exact catalog versions,
  host requirements and named sources before installing. The live inventory
  can start empty. A missing snapshot is an error.
- The command uses the running .NET framework, runtime identifier and loaded
  assembly identities as its host context. An application can supply its own
  context through `await inventory.ApplyLockAsync(lockFilePath, catalog, hostContext)`.
- The local catalog resolves relative archives from its own directory.
  Downloads must match the catalog digest. Each destination is independent.
  Artiferry replaces a managed directory for the same artifact when the
  version or source changes, including downgrades. Replacement covers the
  entire managed directory. Keep unrelated files elsewhere.
- Missing directories are installed again. Matching receipts and existing
  directories skip downloads and installation. This comparison does not scan
  installed file contents. A metadata-only change updates just the receipt.
- Existing unmanaged directories, files, conflicting owners and nested
  installations are rejected. Entries outside the snapshot stay installed.
- A nonzero exit code indicates failure or cancellation. Each successful
  installation is recorded before the next one starts. Fix the problem and
  run the same command again. The lock file stays unchanged.
