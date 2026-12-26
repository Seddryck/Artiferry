using System.Text.Json;
using System.Text.Json.Serialization;

namespace Artiferry.Core;

public class Inventory
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string path;
    private readonly Type? metadataType;

    public Inventory(string inventoryPath)
        : this(inventoryPath, null)
    {
    }

    internal Inventory(string inventoryPath, Type? metadataType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inventoryPath);
        path = Path.GetFullPath(inventoryPath);
        if (Path.GetFileName(path).Length == 0)
            throw new ArgumentException("Specify the inventory file path.", nameof(inventoryPath));
        if (metadataType is { IsAbstract: true })
            throw new ArgumentException("Configure a concrete receipt metadata type.", nameof(metadataType));

        this.metadataType = metadataType;
    }

    /// <summary>Opens a local inventory and validates any existing receipts.</summary>
    public static async Task<Inventory> OpenAsync(string inventoryPath, CancellationToken cancellationToken = default)
    {
        var inventory = new Inventory(inventoryPath);
        await inventory.ListAsync(cancellationToken).ConfigureAwait(false);
        return inventory;
    }

    /// <summary>Opens a local inventory and validates receipts using the configured metadata type.</summary>
    public static async Task<Inventory<TMetadata>> OpenAsync<TMetadata>(
        string inventoryPath, CancellationToken cancellationToken = default)
        where TMetadata : IArtifactMetadata
    {
        var inventory = new Inventory<TMetadata>(inventoryPath);
        await inventory.ListAsync(cancellationToken).ConfigureAwait(false);
        return inventory;
    }

    /// <summary>Selects an installed artifact by ID and optional exact version.</summary>
    public InstalledArtifactRequest Artifact(string id, string? version = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (version is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(version);

        return new(this, id, version);
    }

    public async Task RecordAsync(InstallationReceipt receipt, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stored = Encode(Normalize(receipt));
        EnsureOutsideInstallation(stored.Directory);
        await using var lease = await AcquireWriteLockAsync(cancellationToken).ConfigureAwait(false);
        var entries = await ReadAsync(cancellationToken).ConfigureAwait(false);
        entries[stored.Directory] = stored;
        await SaveAsync(entries.Values, cancellationToken).ConfigureAwait(false);
    }

    public async Task<InstallationReceipt?> FindAsync(string directory, CancellationToken cancellationToken = default)
    {
        var key = DirectoryPaths.Normalize(directory);
        var entries = await ReadAsync(cancellationToken).ConfigureAwait(false);
        return entries.TryGetValue(key, out var stored) ? Decode(stored) : null;
    }

    public async Task<IReadOnlyList<InstallationReceipt>> ListAsync(CancellationToken cancellationToken = default)
    {
        var entries = await ReadAsync(cancellationToken).ConfigureAwait(false);
        return Array.AsReadOnly(entries.Values.Select(Decode).ToArray());
    }

    public async Task<bool> RemoveAsync(string directory, CancellationToken cancellationToken = default)
    {
        var key = DirectoryPaths.Normalize(directory);
        await using var lease = await AcquireWriteLockAsync(cancellationToken).ConfigureAwait(false);
        return await RemoveUnderLockAsync(key, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<InstallationReceipt?> FindArtifactAsync(
        string id, string? version, string? destinationDirectory, CancellationToken cancellationToken)
    {
        if (destinationDirectory is not null)
        {
            var receipt = await FindAsync(destinationDirectory, cancellationToken).ConfigureAwait(false);
            return receipt is not null && Matches(receipt) ? receipt : null;
        }

        var receipts = await ListAsync(cancellationToken).ConfigureAwait(false);
        var matches = receipts.Where(Matches).Take(2).ToArray();
        if (matches.Length > 1)
            throw new InvalidOperationException($"Artifact '{id}' matches multiple installations. Specify a destination directory.");

        return matches.SingleOrDefault();

        bool Matches(InstallationReceipt receipt)
            => receipt.Artifact == id && (version is null || receipt.Version == version);
    }

    internal async Task<bool> RemoveUnderLockAsync(string directory, CancellationToken token)
    {
        var entries = await ReadAsync(token).ConfigureAwait(false);
        if (!entries.Remove(directory))
            return false;

        await SaveAsync(entries.Values, token).ConfigureAwait(false);
        return true;
    }

    internal async Task<FileStream> AcquireWriteLockAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException exception) when (IsLockContention(exception))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(25), token).ConfigureAwait(false);
            }
        }
    }

    internal async Task<InstallationReceipt> RecordCommittedUnderLockAsync(InstallationReceipt receipt)
    {
        try
        {
            // The files are committed. Finish recording independently of caller cancellation.
            var entries = await ReadAsync(CancellationToken.None).ConfigureAwait(false);
            var stored = Encode(receipt);
            if (stored.Metadata is null && entries.TryGetValue(receipt.Directory, out var previous)
                && previous.Artifact == receipt.Artifact && previous.Metadata is { } metadata)
            {
                stored = stored with { Metadata = metadata };
                receipt = Decode(stored);
            }

            entries[stored.Directory] = stored;
            await SaveAsync(entries.Values, CancellationToken.None).ConfigureAwait(false);
            return receipt;
        }
        catch (Exception exception)
        {
            throw new InventoryUpdateException(receipt, exception);
        }
    }

    internal void ValidateMetadata(IArtifactMetadata? metadata)
    {
        if (metadata is not null && metadataType is not null && metadata.GetType() != metadataType)
            throw new ArgumentException($"This inventory requires metadata of type '{metadataType.Name}'.", nameof(metadata));
    }

    internal void EnsureOutsideInstallation(string directory)
    {
        var relative = Path.GetRelativePath(directory, path);
        if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException("Keep the inventory file outside the installation directory.", nameof(directory));
    }

    private static bool IsLockContention(IOException exception)
    {
        var code = exception.HResult & 0xffff;
        return OperatingSystem.IsWindows() ? code is 32 or 33 : code is 11 or 35;
    }

    private static InstallationReceipt Normalize(InstallationReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentException.ThrowIfNullOrWhiteSpace(receipt.Artifact);
        ArgumentException.ThrowIfNullOrWhiteSpace(receipt.Version);
        ArgumentException.ThrowIfNullOrWhiteSpace(receipt.Source);
        ArgumentException.ThrowIfNullOrWhiteSpace(receipt.Directory);
        if (!Path.IsPathFullyQualified(receipt.Directory))
            throw new ArgumentException("An installation receipt requires an absolute directory.", nameof(receipt));

        return receipt with { Directory = DirectoryPaths.Normalize(receipt.Directory) };
    }

    private StoredReceipt Encode(InstallationReceipt receipt)
    {
        ValidateMetadata(receipt.Metadata);
        var data = receipt.Metadata switch
        {
            null => (JsonElement?)null,
            OpaqueMetadata opaque => opaque.Value,
            var value => JsonSerializer.SerializeToElement(value, value.GetType(), JsonOptions),
        };
        if (data is { ValueKind: not JsonValueKind.Object })
            throw new JsonException("Installation metadata must be a JSON object.");

        return new(receipt.Artifact, receipt.Version, receipt.Source, receipt.Directory, data);
    }

    private InstallationReceipt Decode(StoredReceipt stored)
    {
        var receipt = stored.ToReceipt();
        if (stored.Metadata is not { } data)
            return receipt;
        if (metadataType is null)
            return receipt with { Metadata = new OpaqueMetadata(data) };

        try
        {
            var metadata = data.Deserialize(metadataType, JsonOptions) as IArtifactMetadata
                ?? throw new JsonException("Installation metadata must be a JSON object.");
            return receipt with { Metadata = metadata };
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The installation inventory contains malformed metadata.", exception);
        }
    }

    private async Task<Dictionary<string, StoredReceipt>> ReadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var entries = new Dictionary<string, StoredReceipt>(DirectoryPaths.Comparer);
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, useAsync: true);
            var receipts = await JsonSerializer.DeserializeAsync<List<StoredReceipt>>(stream, JsonOptions, token).ConfigureAwait(false)
                ?? throw new InvalidDataException("The installation inventory must be an array of receipts.");
            foreach (var stored in receipts)
            {
                if (stored is null || stored.Metadata is { ValueKind: not JsonValueKind.Object })
                    throw new InvalidDataException("The installation inventory contains a malformed receipt.");

                var directory = Normalize(stored.ToReceipt()).Directory;
                if (!entries.TryAdd(directory, stored with { Directory = directory }))
                    throw new InvalidDataException("The installation inventory contains duplicate installation directories.");
            }
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
        }
        catch (Exception exception) when (exception is ArgumentException or JsonException)
        {
            throw new InvalidDataException("The installation inventory contains malformed data.", exception);
        }

        return entries;
    }

    private async Task SaveAsync(IEnumerable<StoredReceipt> receipts, CancellationToken token)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        var ownsTemporary = false;
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                ownsTemporary = true;
                await JsonSerializer.SerializeAsync(stream, receipts, JsonOptions, token).ConfigureAwait(false);
            }

            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
            ownsTemporary = false;
        }
        finally
        {
            if (ownsTemporary)
                File.Delete(temporary);
        }
    }

    private sealed record StoredReceipt(string Artifact, string Version, string Source, string Directory,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Metadata)
    {
        internal InstallationReceipt ToReceipt() => new(Artifact, Version, Source, Directory);
    }

    private sealed record OpaqueMetadata(JsonElement Value) : IArtifactMetadata;
}
