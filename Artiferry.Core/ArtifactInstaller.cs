using System.IO.Compression;

namespace Artiferry.Core;

public sealed class ArtifactInstaller
{
    private readonly ArtifactFetcher fetcher;
    private readonly InstallationInventory? inventory;
    private readonly List<ArtifactValidation> validations = [];

    public ArtifactInstaller(ArtifactFetcher fetcher)
        => this.fetcher = fetcher ?? throw new ArgumentNullException(nameof(fetcher));

    /// <summary>Creates an installer that records each successful install in the inventory.</summary>
    public ArtifactInstaller(ArtifactFetcher fetcher, InstallationInventory inventory)
        : this(fetcher)
    {
        this.inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
    }

    public ArtifactInstaller AddValidation(ArtifactValidation validation)
    {
        ArgumentNullException.ThrowIfNull(validation);
        lock (validations)
            validations.Add(validation);
        return this;
    }

    /// <summary>Fetches and checks the archive and throws if a validation reports any violations.</summary>
    public async Task ValidateAsync(CancellationToken cancellationToken = default)
    {
        var callbacks = GetValidations();
        await using var zip = await fetcher.FetchAsync(cancellationToken).ConfigureAwait(false);
        using var archive = OpenArchive(zip);
        var entries = ReadEntries(archive, cancellationToken);
        await RunValidationsAsync(entries, callbacks, cancellationToken).ConfigureAwait(false);
    }

    public Task<InstallationReceipt> InstallAsync(
        string destinationDirectory, bool replaceExisting = false, CancellationToken cancellationToken = default)
        => InstallCoreAsync(destinationDirectory, null, replaceExisting, cancellationToken);

    /// <summary>Installs the artifact and attaches application metadata to its receipt.</summary>
    public Task<InstallationReceipt> InstallAsync(string destinationDirectory, IArtifactMetadata metadata,
        bool replaceExisting = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return InstallCoreAsync(destinationDirectory, metadata, replaceExisting, cancellationToken);
    }

    private async Task<InstallationReceipt> InstallCoreAsync(string destinationDirectory, IArtifactMetadata? metadata,
        bool replaceExisting, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var destination = DirectoryPaths.Normalize(destinationDirectory);
        inventory?.EnsureOutsideInstallation(destination);
        inventory?.ValidateMetadata(metadata);
        if (Path.GetDirectoryName(destination) is null)
            throw new ArgumentException("The destination must have a parent directory.", nameof(destinationDirectory));
        if (File.Exists(destination) || (!replaceExisting && Directory.Exists(destination)))
            throw new IOException("The installation destination already exists.");

        var callbacks = GetValidations();
        StagedDirectory? stage = null;
        try
        {
            await using (var zip = await fetcher.FetchAsync(cancellationToken).ConfigureAwait(false))
            {
                using var archive = OpenArchive(zip);
                var entries = ReadEntries(archive, cancellationToken);
                await RunValidationsAsync(entries, callbacks, cancellationToken).ConfigureAwait(false);
                stage = new StagedDirectory(destination);
                await ExtractAsync(entries, stage.StagingPath, cancellationToken).ConfigureAwait(false);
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

    private ArtifactValidation[] GetValidations()
    {
        lock (validations)
            return validations.ToArray();
    }

    private static ZipArchive OpenArchive(Stream zip)
    {
        try
        {
            return new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException)
        {
            throw new ArtifactArchiveException(ArtifactArchiveError.InvalidZip, "The artifact is not a readable ZIP archive.", inner: exception);
        }
    }

    private static IReadOnlyList<ZipArchiveEntry> GetArchiveEntries(ZipArchive archive)
    {
        try
        {
            return archive.Entries;
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException)
        {
            throw new ArtifactArchiveException(ArtifactArchiveError.InvalidZip, "The ZIP archive directory is malformed.", inner: exception);
        }
    }

    private static List<ArchiveEntry> ReadEntries(ZipArchive archive, CancellationToken token)
    {
        var entries = new List<ArchiveEntry>();
        var paths = new Dictionary<string, bool>(DirectoryPaths.Comparer);
        var parents = new HashSet<string>(DirectoryPaths.Comparer);
        foreach (var entry in GetArchiveEntries(archive))
        {
            token.ThrowIfCancellationRequested();
            var path = entry.FullName.Replace('\\', '/');
            var isDirectory = path.EndsWith('/');
            var name = isDirectory ? path[..^1] : path;
            if (name.Split('/').Any(InvalidSegment) || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw new ArtifactArchiveException(ArtifactArchiveError.UnsafeEntry, "The archive contains an unsafe entry path or symbolic link.", name);

            if (!paths.TryAdd(name, isDirectory) || (!isDirectory && parents.Contains(name)))
                throw new ArtifactArchiveException(ArtifactArchiveError.ConflictingEntries, "The archive contains conflicting entries.", name);

            for (var slash = name.LastIndexOf('/'); slash >= 0; slash = name.LastIndexOf('/', slash - 1))
            {
                var parent = name[..slash];
                if (paths.TryGetValue(parent, out var parentIsDirectory) && !parentIsDirectory)
                    throw new ArtifactArchiveException(ArtifactArchiveError.ConflictingEntries, "The archive contains conflicting entries.", name);
                if (!parents.Add(parent))
                    break;
            }

            entries.Add(new(name, isDirectory, entry));
        }

        return entries;
    }

    private static async Task RunValidationsAsync(List<ArchiveEntry> entries, ArtifactValidation[] callbacks, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (callbacks.Length == 0)
            return;

        var files = Array.AsReadOnly(entries.Where(entry => !entry.IsDirectory)
            .Select(entry => new ArtifactFile(entry.Name, () => new ArchiveEntryReadStream(entry.Entry, entry.Name))).ToArray());
        var violations = new List<ArtifactViolation>();
        for (var index = 0; index < callbacks.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var findings = await callbacks[index](files, token).ConfigureAwait(false);
                violations.AddRange(findings);
            }
            catch (Exception exception) when (exception is not (OperationCanceledException or ArtifactArchiveException { Code: ArtifactArchiveError.InvalidZip }))
            {
                violations.Add(new("validation-error", $"Validation {index + 1} failed: {exception.Message}"));
            }
        }

        token.ThrowIfCancellationRequested();
        if (violations.Count > 0)
            throw new ArtifactValidationException(violations);
    }

    private static async Task ExtractAsync(List<ArchiveEntry> entries, string directory, CancellationToken token)
    {
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var target = Path.Combine(directory, entry.Name.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(entry.IsDirectory ? target : Path.GetDirectoryName(target)!);
            if (entry.IsDirectory)
                continue;

            using var content = new ArchiveEntryReadStream(entry.Entry, entry.Name);
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await content.CopyToAsync(output, token).ConfigureAwait(false);
        }
    }

    private static bool InvalidSegment(string segment)
        => segment.Length == 0 || segment is "." or ".." || segment.Contains(':')
            || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || (OperatingSystem.IsWindows() && (segment.EndsWith('.') || segment.EndsWith(' ') || IsWindowsDeviceName(segment)));

    private static bool IsWindowsDeviceName(string segment)
    {
        var extension = segment.IndexOf('.');
        var name = (extension < 0 ? segment : segment[..extension]).TrimEnd(' ').ToUpperInvariant();
        return name is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal)
                || name.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".Contains(name[3]));
    }

    private sealed record ArchiveEntry(string Name, bool IsDirectory, ZipArchiveEntry Entry);
}
