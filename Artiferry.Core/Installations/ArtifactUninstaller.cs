namespace Artiferry.Core;

/// <summary>Removes the installation identified by a current inventory receipt.</summary>
public sealed class ArtifactUninstaller(Inventory inventory)
{
    private readonly Inventory inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));

    /// <summary>Returns true after removing the receipt, including when its directory was already missing.</summary>
    /// <returns>False if the directory has no inventory receipt.</returns>
    public async Task<bool> UninstallAsync(InstallationReceipt receipt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentException.ThrowIfNullOrWhiteSpace(receipt.Directory);
        if (!Path.IsPathFullyQualified(receipt.Directory))
            throw new ArgumentException("An installation receipt requires an absolute directory.", nameof(receipt));

        var directory = DirectoryPaths.Normalize(receipt.Directory);
        await using var lease = await inventory.AcquireWriteLockAsync(cancellationToken).ConfigureAwait(false);
        var current = await inventory.FindAsync(directory, cancellationToken).ConfigureAwait(false);
        if (current is null)
            return false;

        if (!current.MatchesInstallation(receipt with { Directory = directory }))
            throw new InvalidOperationException("The uninstall receipt is stale. Read the current receipt before uninstalling.");

        return await UninstallUnderLockAsync(current.Directory, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Uninstalls the selected receipts in the supplied order, stopping at the first unsuccessful removal.</summary>
    /// <returns>True when all receipts were removed, or false if a receipt was missing from the inventory.</returns>
    /// <remarks>Earlier removals remain committed. Exceptions from <see cref="UninstallAsync"/> propagate to the caller.</remarks>
    public async Task<bool> UninstallManyAsync(IEnumerable<InstallationReceipt> receipts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receipts);
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var receipt in receipts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!await UninstallAsync(receipt, cancellationToken).ConfigureAwait(false))
                return false;
        }

        return true;
    }

    /// <summary>Removes the installations in the current inventory snapshot in order.</summary>
    public async Task CleanAsync(CancellationToken cancellationToken = default)
    {
        var receipts = await inventory.ListAsync(cancellationToken).ConfigureAwait(false);
        await CleanSnapshotAsync(receipts, UninstallAsync, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<bool> UninstallSelectedAsync(
        string id, string? version, string? destinationDirectory, CancellationToken cancellationToken)
    {
        if (destinationDirectory is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

        await using var lease = await inventory.AcquireWriteLockAsync(cancellationToken).ConfigureAwait(false);
        var current = await inventory.FindArtifactAsync(id, version, destinationDirectory, cancellationToken).ConfigureAwait(false);
        return current is not null
            && await UninstallUnderLockAsync(current.Directory, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task CleanSnapshotAsync(IReadOnlyList<InstallationReceipt> receipts,
        Func<InstallationReceipt, CancellationToken, Task<bool>> uninstall, CancellationToken cancellationToken)
    {
        foreach (var receipt in receipts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await uninstall(receipt, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<bool> UninstallUnderLockAsync(string directory, CancellationToken cancellationToken)
    {
        if (Path.GetDirectoryName(directory) is null)
            throw new IOException("An installation directory cannot be a filesystem root.");
        inventory.EnsureOutsideInstallation(directory);
        cancellationToken.ThrowIfCancellationRequested();

        if (DirectoryIsPresent(directory))
            Directory.Delete(directory, recursive: true);

        // Finish recording the removal after deleting the files.
        return await inventory.RemoveUnderLockAsync(directory, CancellationToken.None).ConfigureAwait(false);
    }

    private static bool DirectoryIsPresent(string directory)
    {
        try
        {
            var attributes = File.GetAttributes(directory);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new IOException("The installation path is not a regular directory.");

            return true;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }
}
