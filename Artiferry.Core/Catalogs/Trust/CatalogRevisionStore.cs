using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Artiferry.Core;

/// <summary>One atomic record per source and role. Writers hold the sibling lock across read and replacement.</summary>
internal sealed class CatalogRevisionStore
{
    private readonly string directory;
    private readonly string path;
    private readonly string sourceId;
    private readonly bool publisher;

    internal CatalogRevisionStore(string directory, string sourceId, bool publisher)
    {
        this.directory = DirectoryPaths.Normalize(directory);
        this.sourceId = CatalogSignature.NormalizeSourceId(sourceId);
        this.publisher = publisher;
        var role = publisher ? "publisher" : "consumer";
        path = Path.Combine(this.directory, $"{role}-{this.sourceId}.json");
    }

    internal Task<FileStream> LockAsync(CancellationToken token) => FileWriteLock.AcquireAsync(path, token);

    internal async Task<Entry?> ReadAsync(CancellationToken token, bool allowMissingDirectory = false)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw InvalidState();

            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, useAsync: true);
            if (stream.Length is 0 or > 4096)
                throw InvalidState();

            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 5
                || root.GetProperty("schemaVersion").GetInt32() != 1 || root.GetProperty("sourceId").GetString() != sourceId)
                throw InvalidState();

            var revision = root.GetProperty("revision").GetInt64();
            var digest = root.GetProperty("payloadDigest").GetString();
            if (revision <= 0 || (publisher ? digest is not null : !CatalogDocument.IsSha256Digest(digest))
                || root.GetProperty("checksum").GetString() != Checksum(revision, digest))
                throw InvalidState();

            return new(revision, digest);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException) when (allowMissingDirectory && IsNewDirectory())
        {
            return null;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw InvalidState();
        }
    }

    internal async Task SaveAsync(long revision, string? payloadDigest, CancellationToken token)
    {
        var temporary = Path.Combine(directory, Path.GetRandomFileName());
        var ownsTemporary = false;
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                ownsTemporary = true;
                await JsonSerializer.SerializeAsync(stream, new
                {
                    schemaVersion = 1,
                    sourceId,
                    revision,
                    payloadDigest,
                    checksum = Checksum(revision, payloadDigest),
                }, cancellationToken: token).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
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

    private InvalidDataException InvalidState() => new($"Corrupt catalog revision state for source '{sourceId}'.");

    // A read-only first check may precede directory creation. A file in the
    // path or an unavailable volume must not look like an empty history.
    private bool IsNewDirectory()
    {
        for (var parent = directory; parent is not null; parent = Path.GetDirectoryName(parent))
        {
            try
            {
                return (File.GetAttributes(parent) & FileAttributes.Directory) != 0;
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
            }
        }

        return false;
    }

    // Detect accidental damage even when the file is still valid JSON.
    private string Checksum(long revision, string? digest)
    {
        var value = FormattableString.Invariant($"Artiferry.CatalogRevision/v1\n{sourceId}\n{revision}\n{digest}");
        return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(value)));
    }

    internal sealed record Entry(long Revision, string? PayloadDigest);
}
