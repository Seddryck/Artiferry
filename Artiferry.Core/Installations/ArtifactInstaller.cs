using ArchiveEntry = Artiferry.Core.ZipArchiveLayout.ArchiveEntry;

namespace Artiferry.Core;

public sealed class ArtifactInstaller
{
    private readonly ArtifactFetcher fetcher;
    private readonly Inventory? inventory;
    private readonly FileValidations validations = new();

    public ArtifactInstaller(ArtifactFetcher fetcher)
        => this.fetcher = fetcher ?? throw new ArgumentNullException(nameof(fetcher));

    /// <summary>Creates an installer that records each successful install in the inventory.</summary>
    public ArtifactInstaller(ArtifactFetcher fetcher, Inventory inventory)
        : this(fetcher)
    {
        this.inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
    }

    internal ArtifactInstaller(ArtifactFetcher fetcher, Inventory? inventory, FileValidations validations)
        : this(fetcher)
    {
        this.inventory = inventory;
        this.validations = validations;
    }

    public ArtifactInstaller AddValidation(ArtifactValidation validation)
    {
        validations.Add(validation);
        return this;
    }

    /// <summary>Fetches and checks the archive and throws if a validation reports any violations.</summary>
    public async Task ValidateAsync(CancellationToken cancellationToken = default)
    {
        var callbacks = validations.Capture();
        await using var zip = await fetcher.FetchAsync(cancellationToken).ConfigureAwait(false);
        using var archive = ZipArchiveLayout.Open(zip);
        var entries = ZipArchiveLayout.ReadEntries(archive, cancellationToken);
        await RunValidationsAsync(entries, callbacks, cancellationToken).ConfigureAwait(false);
    }

    public Task<InstallationReceipt> InstallAsync(
        string destinationDirectory, bool replaceExisting = false, CancellationToken cancellationToken = default)
        => InstallCoreAsync(destinationDirectory, null, replaceExisting, validations.Capture(), cancellationToken);

    /// <summary>Installs the artifact and attaches application metadata to its receipt.</summary>
    public Task<InstallationReceipt> InstallAsync(string destinationDirectory, IArtifactMetadata metadata,
        bool replaceExisting = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return InstallCoreAsync(destinationDirectory, metadata, replaceExisting, validations.Capture(), cancellationToken);
    }

    internal async Task<InstallationReceipt> InstallCoreAsync(string destinationDirectory, IArtifactMetadata? metadata,
        bool replaceExisting, ArtifactValidation[] callbacks, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var destination = DirectoryPaths.Normalize(destinationDirectory);
        inventory?.EnsureOutsideInstallation(destination);
        inventory?.ValidateMetadata(metadata);
        if (Path.GetDirectoryName(destination) is null)
            throw new ArgumentException("The destination must have a parent directory.", nameof(destinationDirectory));
        if (File.Exists(destination) || (!replaceExisting && Directory.Exists(destination)))
            throw new IOException("The installation destination already exists.");

        StagedDirectory? stage = null;
        try
        {
            await using (var zip = await fetcher.FetchAsync(cancellationToken).ConfigureAwait(false))
            {
                using var archive = ZipArchiveLayout.Open(zip);
                var entries = ZipArchiveLayout.ReadEntries(archive, cancellationToken);
                await RunValidationsAsync(entries, callbacks, cancellationToken).ConfigureAwait(false);
                stage = new StagedDirectory(destination);
                await ZipArchiveExtraction.ExtractAsync(entries, stage.StagingPath, cancellationToken).ConfigureAwait(false);
            }

            await using var lease = inventory is null
                ? null : await inventory.AcquireWriteLockAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            stage.Promote(replaceExisting);
            var source = fetcher.Source;
            var receipt = new InstallationReceipt(source.Artifact, source.Version, source.Name, destination) { Metadata = metadata };
            return inventory is null ? receipt : await inventory.RecordCommittedUnderLockAsync(receipt).ConfigureAwait(false);
        }
        finally
        {
            stage?.Dispose();
        }
    }

    private static Task RunValidationsAsync(List<ArchiveEntry> entries, ArtifactValidation[] callbacks, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (callbacks.Length == 0)
            return Task.CompletedTask;

        var files = Array.AsReadOnly(entries.Where(entry => !entry.IsDirectory)
            .Select(entry => new ArtifactFile(entry.Name, () => new ArchiveEntryReadStream(entry.Entry, entry.Name))).ToArray());
        return ValidationRunner.RunAsync(callbacks, callback => callback(files, token), "Validation", token);
    }
}
