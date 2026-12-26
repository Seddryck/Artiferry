using System.Text.Json;

namespace Artiferry.Core;

public sealed class ArtifactInstallRequest
{
    private readonly Catalog catalog;
    private readonly string id;
    private readonly string? version;
    private readonly ArtifactHostContext? hostContext;
    private readonly ArtifactSourceOptions sourceOptions = new();
    private readonly List<ArtifactValidation> validations = [];

    internal ArtifactInstallRequest(Catalog catalog, string id, string? version, ArtifactHostContext? hostContext)
    {
        this.catalog = catalog;
        this.id = id;
        this.version = version;
        this.hostContext = hostContext;
    }

    /// <summary>Uses the named catalog archive source for the selected version.</summary>
    public ArtifactInstallRequest FromSource(string name)
    {
        sourceOptions.SetSource(name);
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
        => AddOciManifestValidation(ArtifactFetcher.CreateManifestValidation(predicate, code, message));

    /// <summary>Adds a callback that checks the package files before installation or during validation.</summary>
    public ArtifactInstallRequest AddValidation(ArtifactValidation validation)
    {
        ArgumentNullException.ThrowIfNull(validation);
        lock (validations)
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
        return await installer.InstallAsync(destinationDirectory, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private ArtifactInstaller CreateInstaller(Inventory? inventory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entry = ResolveEntry(cancellationToken);
        var configuration = sourceOptions.Capture();
        var fetcher = configuration.CreateFetcher(configuration.Resolve(entry));
        var installer = inventory is null ? new ArtifactInstaller(fetcher) : new ArtifactInstaller(fetcher, inventory);
        lock (validations)
        {
            foreach (var validation in validations)
                installer.AddValidation(validation);
        }

        return installer;
    }

    private ArtifactEntry ResolveEntry(CancellationToken cancellationToken)
    {
        if (version is null)
        {
            var versions = catalog.GetVersions(id);
            return catalog.FindLatestStable(id, versions, hostContext, cancellationToken)
                ?? throw new InvalidOperationException($"Artifact '{id}' has no compatible stable version.");
        }

        var entry = catalog.GetArtifact(id, version);
        var compatibility = ArtifactCompatibility.Evaluate(entry, hostContext);
        if (!compatibility.IsCompatible)
            throw new ArtifactCompatibilityException(compatibility);

        return entry;
    }
}
