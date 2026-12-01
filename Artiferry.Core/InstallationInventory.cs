using System.Text.Json;

namespace Artiferry.Core;

public sealed class InstallationInventory
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string path;

    public InstallationInventory(string inventoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inventoryPath);
        path = Path.GetFullPath(inventoryPath);
        if (Path.GetFileName(path).Length == 0)
            throw new ArgumentException("Specify the inventory file path.", nameof(inventoryPath));
    }

    public async Task RecordAsync(InstallationReceipt receipt, CancellationToken cancellationToken = default)
    {
        await using var lease = await AcquireWriteLockAsync(cancellationToken).ConfigureAwait(false);
        await RecordUnderLockAsync(receipt, cancellationToken).ConfigureAwait(false);
    }

    public async Task<InstallationReceipt?> FindAsync(string directory, CancellationToken cancellationToken = default)
    {
        var key = DirectoryPaths.Normalize(directory);
        var entries = await ReadAsync(cancellationToken).ConfigureAwait(false);
        return entries.GetValueOrDefault(key);
    }

    public async Task<IReadOnlyList<InstallationReceipt>> ListAsync(CancellationToken cancellationToken = default)
    {
        var entries = await ReadAsync(cancellationToken).ConfigureAwait(false);
        return Array.AsReadOnly(entries.Values.ToArray());
    }

    public async Task<bool> RemoveAsync(string directory, CancellationToken cancellationToken = default)
    {
        var key = DirectoryPaths.Normalize(directory);
        await using var lease = await AcquireWriteLockAsync(cancellationToken).ConfigureAwait(false);
        return await RemoveUnderLockAsync(key, cancellationToken).ConfigureAwait(false);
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

    internal async Task RecordUnderLockAsync(InstallationReceipt receipt, CancellationToken token)
    {
        receipt = Normalize(receipt);
        EnsureOutsideInstallation(receipt.Directory);

        var entries = await ReadAsync(token).ConfigureAwait(false);
        entries[receipt.Directory] = receipt;
        await SaveAsync(entries.Values, token).ConfigureAwait(false);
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

    private async Task<Dictionary<string, InstallationReceipt>> ReadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var entries = new Dictionary<string, InstallationReceipt>(DirectoryPaths.Comparer);
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, useAsync: true);
            var receipts = await JsonSerializer.DeserializeAsync<List<InstallationReceipt>>(stream, JsonOptions, token).ConfigureAwait(false)
                ?? throw new InvalidDataException("The installation inventory must be an array of receipts.");
            foreach (var receipt in receipts)
            {
                var entry = Normalize(receipt);
                if (!entries.TryAdd(entry.Directory, entry))
                    throw new InvalidDataException("The inventory contains duplicate installation directories.");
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

    private async Task SaveAsync(IEnumerable<InstallationReceipt> receipts, CancellationToken token)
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
}
