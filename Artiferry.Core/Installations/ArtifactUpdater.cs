namespace Artiferry.Core;

public sealed class ArtifactUpdater
{
    private readonly Catalog catalog;
    private readonly Inventory inventory;
    private readonly ArtifactHostContext? hostContext;
    private readonly Func<ArtifactSource, ArtifactFetcher> createFetcher;
    private readonly FileValidations validations = new();

    public ArtifactUpdater(Catalog catalog, Inventory inventory)
        : this(catalog, inventory, ArtifactFetcher.CreateDefault)
    {
    }

    public ArtifactUpdater(Catalog catalog, Inventory inventory, Func<ArtifactSource, ArtifactFetcher> createFetcher)
        : this(catalog, inventory, null, createFetcher)
    {
    }

    public ArtifactUpdater(Catalog catalog, Inventory inventory, ArtifactHostContext hostContext)
        : this(catalog, inventory, hostContext, ArtifactFetcher.CreateDefault)
    {
    }

    public ArtifactUpdater(Catalog catalog, Inventory inventory, ArtifactHostContext? hostContext,
        Func<ArtifactSource, ArtifactFetcher> createFetcher)
    {
        this.hostContext = hostContext;
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        this.inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        this.createFetcher = createFetcher ?? throw new ArgumentNullException(nameof(createFetcher));
    }

    internal ArtifactVersionConstraints Constraints { get; init; }

    internal IArtifactMetadata? ReceiptMetadata { get; init; }

    public ArtifactUpdater AddValidation(ArtifactValidation validation)
    {
        validations.Add(validation);
        return this;
    }

    public async Task<UpdatePlan> PlanAsync(
        string directory, string? targetVersion = null, CancellationToken cancellationToken = default)
    {
        ValidateSelection(targetVersion, null);
        var current = await inventory.FindAsync(directory, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException("The inventory has no receipt for the requested directory.");

        return CreatePlan(current, targetVersion, cancellationToken);
    }

    public async Task<InstallationReceipt> ApplyAsync(UpdatePlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();
        if (plan.Target is not { } target)
            return plan.Current;

        inventory.EnsureOutsideInstallation(plan.Current.Directory);
        var callbacks = validations.Capture();
        await using var session = await inventory.BeginWriteAsync(cancellationToken).ConfigureAwait(false);
        var actual = session.Find(plan.Current.Directory);
        if (!plan.Current.MatchesInstallation(actual))
            throw new InvalidOperationException("The update plan is stale. Plan the update again.");

        return await ApplyUnderLockAsync(session, plan, target, callbacks, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<UpdatePlan> PlanSelectedAsync(
        string id, string? version, string? targetVersion, string? destinationDirectory,
        ArtifactSourceOptions.Configuration sourceOptions, CancellationToken cancellationToken)
    {
        ValidateSelection(targetVersion, destinationDirectory);
        var current = await inventory.FindArtifactAsync(id, version, destinationDirectory, cancellationToken).ConfigureAwait(false);
        return CreateSelectedPlan(current, id, targetVersion, sourceOptions, cancellationToken);
    }

    internal async Task<InstallationReceipt> UpdateSelectedAsync(
        string id, string? version, string? targetVersion, string? destinationDirectory,
        ArtifactSourceOptions.Configuration sourceOptions, CancellationToken cancellationToken)
    {
        ValidateSelection(targetVersion, destinationDirectory);
        var callbacks = validations.Capture();
        await using var session = await inventory.BeginWriteAsync(cancellationToken).ConfigureAwait(false);
        var current = session.FindArtifact(id, version, destinationDirectory);
        var plan = CreateSelectedPlan(current, id, targetVersion, sourceOptions, cancellationToken);
        if (plan.Target is not { } target)
            return plan.Current;

        inventory.EnsureOutsideInstallation(plan.Current.Directory);
        return await ApplyUnderLockAsync(session, plan, target, callbacks, cancellationToken).ConfigureAwait(false);
    }

    private static void ValidateSelection(string? targetVersion, string? destinationDirectory)
    {
        if (!string.IsNullOrEmpty(targetVersion))
            ArgumentException.ThrowIfNullOrWhiteSpace(targetVersion);
        if (destinationDirectory is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
    }

    private UpdatePlan CreateSelectedPlan(InstallationReceipt? current, string id, string? targetVersion,
        ArtifactSourceOptions.Configuration options, CancellationToken token)
        => CreatePlan(current ?? throw new KeyNotFoundException($"No installed artifact matches the selection for '{id}'."),
            targetVersion, token, options);

    private async Task<InstallationReceipt> ApplyUnderLockAsync(
        Inventory.WriteSession session, UpdatePlan plan, ArtifactSource target, ArtifactValidation[] callbacks, CancellationToken cancellationToken)
    {
        inventory.ValidateMetadata(plan.ReceiptMetadata);
        var fetcher = plan.SourceOptions.Bind(target, createFetcher);

        var installer = new ArtifactInstaller(fetcher);
        var receipt = await installer.InstallCoreAsync(plan.Current.Directory, plan.ReceiptMetadata, replaceExisting: true,
            callbacks, cancellationToken).ConfigureAwait(false);
        return await session.RecordCommittedAsync(receipt).ConfigureAwait(false);
    }

    private UpdatePlan CreatePlan(InstallationReceipt current, string? targetVersion, CancellationToken cancellationToken,
        ArtifactSourceOptions.Configuration? sourceOptions = null)
    {
        if (string.IsNullOrEmpty(targetVersion))
        {
            var rejected = new List<ArtifactCompatibilityResult>();
            var latest = FindNewerStableVersion(current, rejected, cancellationToken);
            return new(current, latest is null ? null : ResolveSource(latest), rejected.AsReadOnly(), sourceOptions, ReceiptMetadata);
        }

        var entry = catalog.ResolveExact(current.Artifact, targetVersion, hostContext, Constraints, current.Version);

        return new(current, targetVersion == current.Version ? null : ResolveSource(entry),
            sourceOptions: sourceOptions, receiptMetadata: ReceiptMetadata);

        ArtifactSource ResolveSource(ArtifactEntry selected) => (sourceOptions ?? ArtifactSourceOptions.Configuration.Default).Resolve(selected);
    }

    private ArtifactEntry? FindNewerStableVersion(InstallationReceipt current, List<ArtifactCompatibilityResult> rejected,
        CancellationToken cancellationToken)
    {
        if (Constraints.Policy == UpdatePolicy.Pinned || !catalog.TryGetVersions(current.Artifact, out var candidates))
            return null;

        var installed = Catalog.ParseArtifactVersion(current.Version, out var installedPrerelease)
            ?? throw new InvalidOperationException("The installed version cannot be ordered. Specify a target version.");

        return catalog.FindLatestStable(current.Artifact, candidates, hostContext, cancellationToken,
            candidate => (candidate > installed || (candidate == installed && installedPrerelease))
                && Constraints.AllowsStable(candidate, installed), rejected);
    }
}
