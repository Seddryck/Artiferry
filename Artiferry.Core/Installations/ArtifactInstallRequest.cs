using System.Text.Json;

namespace Artiferry.Core;

public sealed class ArtifactInstallRequest
{
    private readonly Catalog catalog;
    private readonly string id;
    private readonly string? version;
    private readonly ArtifactHostContext? hostContext;
    private readonly ArtifactSourceOptions sourceOptions = new();
    private readonly FileValidations validations = new();
    private ArtifactVersionConstraints constraints;
    private IArtifactMetadata? receiptMetadata;
    private bool replaceExisting;

    internal ArtifactInstallRequest(Catalog catalog, string id, string? version, ArtifactHostContext? hostContext)
    {
        this.catalog = catalog;
        this.id = id;
        this.version = version;
        this.hostContext = hostContext;
    }

    /// <summary>Limits the selected artifact version to a NuGet interval, including when a version is explicit.</summary>
    public ArtifactInstallRequest WithVersionRange(string versionRange)
    {
        constraints = constraints.WithRange(versionRange);
        return this;
    }

    /// <summary>Uses the named catalog archive source for the selected version.</summary>
    public ArtifactInstallRequest FromSource(string name)
    {
        sourceOptions.SetSource(name);
        return this;
    }

    /// <summary>Uses a caller-owned client for HTTPS ZIP downloads during validation and installation.</summary>
    public ArtifactInstallRequest WithHttpClient(HttpClient client)
    {
        sourceOptions.SetHttpClient(client);
        return this;
    }

    /// <summary>Attaches application metadata to the returned receipt and any recorded inventory entry.</summary>
    public ArtifactInstallRequest WithReceiptMetadata(IArtifactMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        receiptMetadata = metadata;
        return this;
    }

    /// <summary>Allows a validated, staged installation to replace an existing destination directory.</summary>
    public ArtifactInstallRequest ReplaceExisting(bool enabled = true)
    {
        replaceExisting = enabled;
        return this;
    }

    /// <summary>Uses the configured registry client when fetching from an OCI source.</summary>
    public ArtifactInstallRequest WithOciRegistryClient(OciRegistryClient client)
    {
        sourceOptions.SetRegistryClient(client);
        return this;
    }

    /// <summary>Validates the verified OCI manifest before its archive blob is fetched.</summary>
    public ArtifactInstallRequest AddOciManifestValidation(OciManifestValidation validation)
    {
        sourceOptions.AddManifestValidation(validation);
        return this;
    }

    /// <summary>Adds a predicate with an explicit violation code and message to report when it returns false.</summary>
    public ArtifactInstallRequest AddOciManifestValidation(Func<JsonElement, bool> predicate, string code, string message)
        => AddOciManifestValidation(ArtifactSourceOptions.CreateManifestValidation(predicate, code, message));

    /// <summary>Adds a callback that checks the package files before installation or during validation.</summary>
    public ArtifactInstallRequest AddValidation(ArtifactValidation validation)
    {
        validations.Add(validation);
        return this;
    }

    /// <summary>Checks the archive and runs the registered callbacks without installing it.</summary>
    public async Task ValidateAsync(CancellationToken cancellationToken = default)
    {
        var installer = CreateInstaller(null, cancellationToken);
        await installer.ValidateAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Installs from the selected catalog archive source.</summary>
    public Task<InstallationReceipt> InstallAsync(
        string destinationDirectory, CancellationToken cancellationToken = default)
        => InstallAsync(destinationDirectory, inventory: null, cancellationToken);

    /// <summary>Installs from the selected catalog archive source and records the receipt if an inventory is supplied.</summary>
    public async Task<InstallationReceipt> InstallAsync(
        string destinationDirectory, Inventory? inventory, CancellationToken cancellationToken = default)
    {
        var installer = CreateInstaller(inventory, cancellationToken);
        var installation = receiptMetadata is { } metadata
            ? installer.InstallAsync(destinationDirectory, metadata, replaceExisting, cancellationToken)
            : installer.InstallAsync(destinationDirectory, replaceExisting, cancellationToken);
        return await installation.ConfigureAwait(false);
    }

    private ArtifactInstaller CreateInstaller(Inventory? inventory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var limits = constraints;
        var entry = version is not null
            ? catalog.ResolveExact(id, version, hostContext, limits)
            : catalog.FindLatestStable(id, catalog.GetVersions(id), hostContext, cancellationToken, candidate => limits.AllowsStable(candidate))
                ?? throw new InvalidOperationException(limits.Range is null
                    ? $"Artifact '{id}' has no compatible stable version."
                    : $"Artifact '{id}' has no compatible stable version in range {limits.Range}.");
        var configuration = sourceOptions.Capture();
        var fetcher = configuration.Bind(configuration.Resolve(entry), ArtifactFetcher.CreateDefault);
        return new ArtifactInstaller(fetcher, inventory, validations);
    }
}
