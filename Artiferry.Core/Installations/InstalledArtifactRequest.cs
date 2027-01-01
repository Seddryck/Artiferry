using System.Text.Json;

namespace Artiferry.Core;

public sealed class InstalledArtifactRequest
{
    private readonly Inventory inventory;
    private readonly string id;
    private readonly string? version;
    private readonly ArtifactSourceOptions sourceOptions = new();
    private ArtifactVersionConstraints constraints;
    private IArtifactMetadata? receiptMetadata;

    internal InstalledArtifactRequest(Inventory inventory, string id, string? version)
    {
        this.inventory = inventory;
        this.id = id;
        this.version = version;
    }

    /// <summary>Removes the matching installation and its inventory receipt.</summary>
    /// <returns>False if no installation matches the selection.</returns>
    /// <exception cref="InvalidOperationException">Multiple installations match. Specify a destination directory.</exception>
    public Task<bool> UninstallAsync(string? destinationDirectory = null, CancellationToken cancellationToken = default)
        => new ArtifactUninstaller(inventory).UninstallSelectedAsync(id, version, destinationDirectory, cancellationToken);

    /// <summary>Limits update targets to a NuGet interval without changing the installed version filter.</summary>
    public InstalledArtifactRequest WithVersionRange(string versionRange)
    {
        constraints = constraints.WithRange(versionRange);
        return this;
    }

    /// <summary>Limits updates relative to the installed version. The default allows any major version.</summary>
    public InstalledArtifactRequest WithUpdatePolicy(UpdatePolicy policy)
    {
        constraints = constraints.WithPolicy(policy);
        return this;
    }

    /// <summary>Replaces receipt metadata on successful updates, including updates applied from a plan.</summary>
    public InstalledArtifactRequest WithReceiptMetadata(IArtifactMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        receiptMetadata = metadata;
        return this;
    }

    /// <summary>Uses the named catalog archive source for an update.</summary>
    public InstalledArtifactRequest FromSource(string name)
    {
        sourceOptions.SetSource(name);
        return this;
    }

    /// <summary>Uses the configured registry client when updating from an OCI source.</summary>
    public InstalledArtifactRequest WithOciRegistryClient(OciRegistryClient client)
    {
        sourceOptions.SetRegistryClient(client);
        return this;
    }

    /// <summary>Validates the verified OCI manifest before its archive blob is fetched.</summary>
    public InstalledArtifactRequest AddOciManifestValidation(OciManifestValidation validation)
    {
        sourceOptions.AddManifestValidation(validation);
        return this;
    }

    /// <summary>Adds a predicate with an explicit violation code and message to report when it returns false.</summary>
    public InstalledArtifactRequest AddOciManifestValidation(Func<JsonElement, bool> predicate, string code, string message)
        => AddOciManifestValidation(ArtifactSourceOptions.CreateManifestValidation(predicate, code, message));

    /// <summary>Previews the update for the matching installation without fetching the archive.</summary>
    public Task<UpdatePlan> PlanAsync(
        Catalog catalog,
        string? targetVersion = null,
        string? destinationDirectory = null,
        ArtifactHostContext? hostContext = null,
        CancellationToken cancellationToken = default)
        => CreateUpdater(catalog, hostContext)
            .PlanSelectedAsync(id, version, targetVersion, destinationDirectory, sourceOptions.Capture(), cancellationToken);

    /// <summary>Updates the matching installation to an exact or newer compatible stable catalog version.</summary>
    /// <returns>The current receipt if no update is available, or the receipt from the updated installation.</returns>
    public Task<InstallationReceipt> UpdateAsync(
        Catalog catalog,
        string? targetVersion = null,
        string? destinationDirectory = null,
        ArtifactHostContext? hostContext = null,
        CancellationToken cancellationToken = default)
        => CreateUpdater(catalog, hostContext)
            .UpdateSelectedAsync(id, version, targetVersion, destinationDirectory, sourceOptions.Capture(), cancellationToken);

    private ArtifactUpdater CreateUpdater(Catalog catalog, ArtifactHostContext? hostContext)
        => new(catalog, inventory, hostContext, ArtifactFetcher.CreateDefault)
        {
            Constraints = constraints,
            ReceiptMetadata = receiptMetadata,
        };
}
