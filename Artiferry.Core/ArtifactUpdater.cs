using OrasProject.Oras.Registry.Remote.Auth;

namespace Artiferry.Core;

public sealed class ArtifactUpdater
{
    private static readonly HttpClient SharedHttpClient = new();
    private static readonly IClient SharedOrasClient = new Client();
    private readonly Catalog catalog;
    private readonly InstallationInventory inventory;
    private readonly ArtifactHostContext? hostContext;
    private readonly Func<ArtifactSource, ArtifactFetcher> createFetcher;
    private readonly List<ArtifactValidation> validations = [];

    public ArtifactUpdater(Catalog catalog, InstallationInventory inventory)
        : this(catalog, inventory, CreateDefaultFetcher)
    {
    }

    public ArtifactUpdater(Catalog catalog, InstallationInventory inventory, Func<ArtifactSource, ArtifactFetcher> createFetcher)
        : this(catalog, inventory, null, createFetcher)
    {
    }

    public ArtifactUpdater(Catalog catalog, InstallationInventory inventory, ArtifactHostContext hostContext)
        : this(catalog, inventory, hostContext, CreateDefaultFetcher)
    {
    }

    public ArtifactUpdater(Catalog catalog, InstallationInventory inventory, ArtifactHostContext? hostContext,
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

        if (string.IsNullOrEmpty(targetVersion))
        {
            var rejected = new List<ArtifactCompatibilityResult>();
            var latest = FindNewerStableVersion(current, rejected, cancellationToken);
            return new(current, latest?.GetSource(), rejected.AsReadOnly());
        }

        var entry = catalog.GetArtifact(current.Artifact, targetVersion);
        var compatibility = ArtifactCompatibility.Evaluate(entry, hostContext);
        if (!compatibility.IsCompatible)
            throw new ArtifactCompatibilityException(compatibility);

        return new(current, targetVersion == current.Version ? null : entry.GetSource());
    }

    public async Task<InstallationReceipt> ApplyAsync(UpdatePlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();
        if (plan.Target is not { } target)
            return plan.Current;

        await using var lease = await inventory.AcquireWriteLockAsync(cancellationToken).ConfigureAwait(false);
        var actual = await inventory.FindAsync(plan.Current.Directory, cancellationToken).ConfigureAwait(false);
        if (actual != plan.Current)
            throw new InvalidOperationException("The update plan is stale. Plan the update again.");

        var fetcher = createFetcher(target);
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
        try
        {
            // The installation has committed. Save its receipt even if the caller cancels now.
            await inventory.RecordUnderLockAsync(receipt, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new InstallationInventoryUpdateException(receipt, exception);
        }

        return receipt;
    }

    private static ArtifactFetcher CreateDefaultFetcher(ArtifactSource source)
        => source.Kind switch
        {
            ArtifactSourceKind.FileZip => new(source),
            ArtifactSourceKind.HttpsZip => new(source, SharedHttpClient),
            ArtifactSourceKind.Oci => new(source, SharedOrasClient),
            _ => throw new ArgumentException("The artifact source kind is unsupported.", nameof(source)),
        };

    private static Version? ParseVersion(string value, out bool prerelease)
    {
        var suffix = value.IndexOf('+');
        if (suffix >= 0)
            value = value[..suffix];
        var separator = value.IndexOf('-');
        prerelease = separator >= 0;
        var numbers = prerelease ? value[..separator] : value;
        return Version.TryParse(numbers, out var version)
            ? new Version(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0))
            : null;
    }

    private ArtifactEntry? FindNewerStableVersion(InstallationReceipt current, List<ArtifactCompatibilityResult> rejected,
        CancellationToken cancellationToken)
    {
        if (!catalog.TryGetVersions(current.Artifact, out var candidates))
            return null;

        var installed = ParseVersion(current.Version, out var installedPrerelease)
            ?? throw new InvalidOperationException("The installed version cannot be ordered. Specify a target version.");

        Version? latest = null;
        ArtifactEntry? target = null;
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parsed = ParseVersion(candidate, out var prerelease);
            if (parsed is null || prerelease)
                continue;
            if (parsed < installed || (parsed == installed && !installedPrerelease))
                continue;

            var entry = catalog.GetArtifact(current.Artifact, candidate);
            var compatibility = ArtifactCompatibility.Evaluate(entry, hostContext);
            if (!compatibility.IsCompatible)
            {
                rejected.Add(compatibility);
                continue;
            }

            if (latest is null || parsed > latest || (parsed == latest && string.CompareOrdinal(candidate, target!.Version) < 0))
            {
                latest = parsed;
                target = entry;
            }
        }

        return target;
    }
}
