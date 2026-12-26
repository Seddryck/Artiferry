# How to contribute

By participating in Artiferry, you agree to follow the
[Code of Conduct](CODE_OF_CONDUCT.md).

## Report an issue

Search [existing issues](https://github.com/Seddryck/Artiferry/issues) before
opening a new one. Describe the expected and actual behavior, the version or
commit you used, and the smallest example that demonstrates the problem. For
security issues, follow the [security policy](SECURITY.md).

## Make a change

1. Create a topic branch from `main`.
2. Keep each commit focused and use a Conventional Commit message, such as
   `docs: clarify the contribution workflow`.
3. Add or update relevant tests and documentation. Run focused checks first.
4. Open a pull request against `main` with a Conventional Commit title.
   Describe the change, list the checks you ran, and link the issue if one exists.

## Local validation

Use the .NET 10 SDK to build for .NET 8, 9, and 10. Install all three runtimes
to run the full test suite. From the repository root, run
`dotnet build Artiferry.slnx` and `dotnet test Artiferry.slnx`.

To calculate the repository version locally, run:

```sh
dotnet tool restore
dotnet tool run dotnet-gitversion /output json
```

To enable the repository hooks, install `@commitlint/cli` and
`@commitlint/config-conventional`, make `commitlint` available on `PATH`,
and run `git config --local core.hooksPath .githooks`. Restore the solution's
dependencies before pushing so the StyleCop check can run without restoring.

## Branding

The grayscale source masks are in `assets/logo/layers`. Each mask uses white
for coverage and black for transparency. Keep the existing canvas sizes to
preserve alignment. The palettes are defined in `Build-Logo.ps1`.

With PowerShell and ImageMagick 7 on your PATH, run `./Build-Logo.ps1` to render
the coastal, black, and white logo and icon sets to `artifacts/branding`.
Pass `-Version <semver>` to also produce a versioned ZIP.

When changing the artwork, refresh the tracked README logo and NuGet icon using
the same ImageMagick version as CI.

```powershell
./Build-Logo.ps1
Copy-Item artifacts/branding/artiferry-logo-coastal-470.png docs/assets/images/artiferry-logo.png -Force
Copy-Item artifacts/branding/artiferry-icon-coastal-128.png docs/assets/images/artiferry-icon.png -Force
```
