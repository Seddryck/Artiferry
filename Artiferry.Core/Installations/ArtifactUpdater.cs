namespace Artiferry.Core;

public sealed class ArtifactUpdater
{
    private readonly Catalog catalog;
    private readonly Inventory inventory;
    private readonly ArtifactHostContext? hostContext;
    private readonly Func<ArtifactSource, ArtifactFetcher> createFetcher;
    private readonly List<ArtifactValidation> validations = [];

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

    public ArtifactUpdater AddValidation(ArtifactValidation validation)
    {
        ArgumentNullException.ThrowIfNull(validation);
        lock (validations)
            validations.Add(validation);
        return this;
    }

    public async Task<UpdatePlan> PlanAsync(
        string directory, string? targetVersion = null, CancellationToken cancellationToken = default)
    {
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
        await using var lease = await inventory.AcquireWriteLockAsync(cancellationToken).ConfigureAwait(false);
        var actual = await inventory.FindAsync(plan.Current.Directory, cancellationToken).ConfigureAwait(false);
        if (!plan.Current.MatchesInstallation(actual))
            throw new InvalidOperationException("The update plan is stale. Plan the update again.");

        return await ApplyUnderLockAsync(plan, target, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<UpdatePlan> PlanSelectedAsync(
        string id, string? version, string? targetVersion, string? destinationDirectory,
        ArtifactSourceOptions.Configuration sourceOptions, CancellationToken cancellationToken)
    {
        ValidateSelection(targetVersion, destinationDirectory);
        return await CreateSelectedPlanAsync(id, version, targetVersion, destinationDirectory, sourceOptions, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<InstallationReceipt> UpdateSelectedAsync(
        string id, string? version, string? targetVersion, string? destinationDirectory,
        ArtifactSourceOptions.Configuration sourceOptions, CancellationToken cancellationToken)
    {
        ValidateSelection(targetVersion, destinationDirectory);
        await using var lease = await inventory.AcquireWriteLockAsync(cancellationToken).ConfigureAwait(false);
        var plan = await CreateSelectedPlanAsync(id, version, targetVersion, destinationDirectory, sourceOptions, cancellationToken).ConfigureAwait(false);
        if (plan.Target is not { } target)
            return plan.Current;

        inventory.EnsureOutsideInstallation(plan.Current.Directory);
        return await ApplyUnderLockAsync(plan, target, cancellationToken).ConfigureAwait(false);
    }

    private static void ValidateSelection(string? targetVersion, string? destinationDirectory)
    {
        if (targetVersion is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(targetVersion);
        if (destinationDirectory is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
    }

    private async Task<UpdatePlan> CreateSelectedPlanAsync(
        string id, string? version, string? targetVersion, string? destinationDirectory,
        ArtifactSourceOptions.Configuration sourceOptions, CancellationToken cancellationToken)
    {
        var current = await inventory.FindArtifactAsync(id, version, destinationDirectory, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"No installed artifact matches the selection for '{id}'.");

        return CreatePlan(current, targetVersion, cancellationToken, sourceOptions);
    }

    private async Task<InstallationReceipt> ApplyUnderLockAsync(
        UpdatePlan plan, ArtifactSource target, CancellationToken cancellationToken)
    {
        var fetcher = plan.SourceOptions?.CreateFetcher(target) ?? createFetcher(target);
        if (!ReferenceEquals(fetcher.Source, target))
            throw new InvalidOperationException("The fetcher must use the source selected in the update plan.");

        var installer = new ArtifactInstaller(fetcher);
        lock (validations)
        {
            foreach (var validation in validations)
                installer.AddValidation(validation);
        }
        var receipt = await installer.InstallAsync(plan.Current.Directory, replaceExisting: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return await inventory.RecordCommittedUnderLockAsync(receipt).ConfigureAwait(false);
    }

    private UpdatePlan CreatePlan(InstallationReceipt current, string? targetVersion, CancellationToken cancellationToken,
        ArtifactSourceOptions.Configuration? sourceOptions = null)
    {
        if (string.IsNullOrEmpty(targetVersion))
        {
            var rejected = new List<ArtifactCompatibilityResult>();
            var latest = FindNewerStableVersion(current, rejected, cancellationToken);
            return new(current, latest is null ? null : ResolveSource(latest), rejected.AsReadOnly(), sourceOptions);
        }

        var entry = catalog.GetArtifact(current.Artifact, targetVersion);
        var compatibility = ArtifactCompatibility.Evaluate(entry, hostContext);
        if (!compatibility.IsCompatible)
            throw new ArtifactCompatibilityException(compatibility);

        return new(current, targetVersion == current.Version ? null : ResolveSource(entry), sourceOptions: sourceOptions);

        ArtifactSource ResolveSource(ArtifactEntry selected) => sourceOptions?.Resolve(selected) ?? selected.GetSource();
    }

    private ArtifactEntry? FindNewerStableVersion(InstallationReceipt current, List<ArtifactCompatibilityResult> rejected,
        CancellationToken cancellationToken)
    {
        if (!catalog.TryGetVersions(current.Artifact, out var candidates))
            return null;

        var installed = Catalog.ParseArtifactVersion(current.Version, out var installedPrerelease)
            ?? throw new InvalidOperationException("The installed version cannot be ordered. Specify a target version.");

        return catalog.FindLatestStable(current.Artifact, candidates, hostContext, cancellationToken,
            candidate => candidate > installed || (candidate == installed && installedPrerelease), rejected);
    }
}
