namespace Artiferry.Core;

public partial class Inventory
{
    /// <summary>Inspects a tracked directory, returning null if there is no receipt.</summary>
    public async Task<InstallationInspection?> InspectAsync(string directory, InstallationValidation? validate = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var receipt = await FindAsync(directory, cancellationToken).ConfigureAwait(false);
        return receipt is null ? null : await InspectReceiptAsync(receipt, validate, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Inspects one inventory snapshot in receipt order without holding a write lock.</summary>
    public async Task<IReadOnlyList<InstallationInspection>> InspectAllAsync(InstallationValidation? validate = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var receipts = await ListAsync(cancellationToken).ConfigureAwait(false);
        var results = new List<InstallationInspection>(receipts.Count);
        foreach (var receipt in receipts)
            results.Add(await InspectReceiptAsync(receipt, validate, cancellationToken).ConfigureAwait(false));

        return results.AsReadOnly();
    }

    private static async Task<InstallationInspection> InspectReceiptAsync(
        InstallationReceipt receipt, InstallationValidation? validate, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(receipt.Directory);
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                return new(receipt, InstallationStatus.Missing, []);
            }

            if (!attributes.HasFlag(FileAttributes.Directory))
                return new(receipt, InstallationStatus.Invalid, [new("not-directory", "The installation path is a file.")]);

            var files = ReadInstalledFiles(receipt.Directory, token);
            if (validate is not null)
            {
                await ValidationRunner.RunAsync<InstallationValidation>([validate],
                    callback => callback(receipt, files, token), "Installation validation", token).ConfigureAwait(false);
            }

            token.ThrowIfCancellationRequested();
            return new(receipt, InstallationStatus.Healthy, []);
        }
        catch (ArtifactValidationException error)
        {
            return new(receipt, InstallationStatus.Invalid, error.Violations);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            token.ThrowIfCancellationRequested();
            return new(receipt, InstallationStatus.Unreadable, [new("read-error", error.Message)]);
        }
    }

    private static IReadOnlyList<ArtifactFile> ReadInstalledFiles(string root, CancellationToken token)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        var files = new List<ArtifactFile>();
        while (pending.TryPop(out var directory))
        {
            token.ThrowIfCancellationRequested();
            RejectLinks(directory, root);
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(path);
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Cannot inspect a linked installation entry.");

                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    pending.Push(path);
                }
                else
                {
                    var name = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
                    files.Add(new(name, () =>
                    {
                        RejectLinks(path, root);
                        return File.OpenRead(path);
                    }));
                }
            }
        }

        files.Sort((left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));
        return files.AsReadOnly();
    }

    private static void RejectLinks(string path, string root)
    {
        while (true)
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Cannot inspect a linked installation entry.");
            if (DirectoryPaths.Comparer.Equals(path, root))
                return;

            path = Path.GetDirectoryName(path)!;
        }
    }
}
