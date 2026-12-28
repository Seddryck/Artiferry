namespace Artiferry.Core;

public partial class Inventory
{
    internal async Task<WriteSession> BeginWriteAsync(CancellationToken token)
    {
        var lease = await FileWriteLock.AcquireAsync(path, token).ConfigureAwait(false);
        try
        {
            var entries = await ReadAsync(token).ConfigureAwait(false);
            return new WriteSession(this, lease, entries);
        }
        catch
        {
            await lease.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal sealed class WriteSession(Inventory owner, FileStream lease, Dictionary<string, StoredReceipt> entries) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => lease.DisposeAsync();

        internal IReadOnlyDictionary<string, StoredReceipt> Entries => entries;

        internal InstallationReceipt? Find(string directory) => owner.Find(entries, directory);

        internal InstallationReceipt? FindArtifact(string id, string? version, string? destinationDirectory)
            => owner.FindArtifact(entries, id, version, destinationDirectory);

        internal Task RecordAsync(StoredReceipt stored, CancellationToken token)
        {
            entries[stored.Directory] = stored;
            return owner.SaveAsync(entries.Values, token);
        }

        internal async Task<bool> RemoveAsync(string directory, CancellationToken token)
        {
            if (!entries.Remove(directory))
                return false;

            await owner.SaveAsync(entries.Values, token).ConfigureAwait(false);
            return true;
        }

        // Promotion has succeeded. Finish the receipt even if the caller cancels.
        internal async Task<InstallationReceipt> RecordCommittedAsync(InstallationReceipt receipt, bool preserveExistingMetadata = true)
        {
            try
            {
                var stored = owner.Encode(receipt);
                if (preserveExistingMetadata && stored.Metadata is null && entries.TryGetValue(receipt.Directory, out var previous)
                    && previous.Artifact == receipt.Artifact && previous.Metadata is { } metadata)
                {
                    stored = stored with { Metadata = metadata };
                    receipt = owner.Decode(stored);
                }

                await RecordAsync(stored, CancellationToken.None).ConfigureAwait(false);
                return receipt;
            }
            catch (Exception exception)
            {
                throw new InventoryUpdateException(receipt, exception);
            }
        }
    }
}
