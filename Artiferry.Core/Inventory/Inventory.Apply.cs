using System.Text.Json;
using System.Text.Json.Nodes;

namespace Artiferry.Core;

public partial class Inventory
{
    /// <summary>Applies an inventory snapshot to the recorded destinations using exact catalog versions and sources.</summary>
    /// <returns>The number of installations or receipts changed. Completed entries remain committed on failure.</returns>
    public async Task<int> ApplyLockAsync(string lockFilePath, Catalog catalog, ArtifactHostContext? hostContext = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var snapshot = new Inventory(lockFilePath);
        if (DirectoryPaths.Comparer.Equals(snapshot.path, path) || DirectoryPaths.Comparer.Equals(snapshot.path, path + ".lock"))
            throw new ArgumentException("The lock file must be separate from the live inventory and its write lock.", nameof(lockFilePath));

        var desired = await ReadFileAsync(snapshot.path, allowMissing: false, cancellationToken).ConfigureAwait(false);
        if (desired.Count == 0)
            return 0;

        // Check the whole snapshot before creating a write session or fetching any archives.
        var plan = new List<(InstallationReceipt Receipt, ArtifactSource Source)>(desired.Count);
        foreach (var stored in desired.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureOutsideInstallation(stored.Directory);
            snapshot.EnsureOutsideInstallation(stored.Directory);
            var entry = catalog.ResolveExact(stored.Artifact, stored.Version, hostContext);
            try
            {
                plan.Add((Decode(stored), entry.GetSource(stored.Source)));
            }
            catch (KeyNotFoundException exception)
            {
                throw new KeyNotFoundException($"Source '{stored.Source}' is unavailable for '{stored.Artifact}' version '{stored.Version}'.", exception);
            }
        }

        await using var session = await BeginWriteAsync(cancellationToken).ConfigureAwait(false);
        CheckDestinations(desired, session.Entries);
        var changes = 0;
        foreach (var (receipt, source) in plan)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = receipt.Directory;
            var exists = Directory.Exists(directory);
            var current = session.Find(directory);
            if (exists && receipt.MatchesInstallation(current))
            {
                var target = desired[directory];
                if (SameMetadata(target.Metadata, session.Entries[directory].Metadata))
                    continue;

                await session.RecordAsync(target, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var installer = new ArtifactInstaller(ArtifactFetcher.CreateDefault(source));
                var installed = await installer.InstallCoreAsync(directory, receipt.Metadata, replaceExisting: current is not null && exists,
                    [], cancellationToken).ConfigureAwait(false);
                await session.RecordCommittedAsync(installed, preserveExistingMetadata: false).ConfigureAwait(false);
            }

            changes++;
        }

        return changes;
    }

    private static bool SameMetadata(JsonElement? left, JsonElement? right)
        => left is null || right is null ? left is null && right is null
            : JsonNode.DeepEquals(JsonNode.Parse(left.Value.GetRawText()), JsonNode.Parse(right.Value.GetRawText()));

    private static void CheckDestinations(Dictionary<string, StoredReceipt> desired, IReadOnlyDictionary<string, StoredReceipt> live)
    {
        // Replacing a parent would remove a nested installation, including one outside the snapshot.
        foreach (var directory in live.Keys.Union(desired.Keys, DirectoryPaths.Comparer))
        {
            var requested = desired.ContainsKey(directory);
            for (var parent = Path.GetDirectoryName(directory); parent is not null; parent = Path.GetDirectoryName(parent))
            {
                if (desired.ContainsKey(parent) || (requested && live.ContainsKey(parent)))
                    throw new IOException($"Conflicting installation directories '{parent}' and '{directory}'.");
            }

            if (!requested)
                continue;

            if (live.TryGetValue(directory, out var current) && current.Artifact != desired[directory].Artifact)
                throw new IOException($"Destination '{directory}' belongs to another artifact '{current.Artifact}'.");
            if (Path.GetDirectoryName(directory) is null || File.Exists(directory)
                || (Directory.Exists(directory) && (current is null || File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))))
                throw new IOException($"Destination '{directory}' is not a managed installation directory.");
        }
    }
}
