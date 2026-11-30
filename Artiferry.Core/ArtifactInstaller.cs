using System.IO.Compression;

namespace Artiferry.Core;

public sealed class ArtifactInstaller
{
    private readonly ArtifactFetcher fetcher;

    public ArtifactInstaller(ArtifactFetcher fetcher)
        => this.fetcher = fetcher ?? throw new ArgumentNullException(nameof(fetcher));

    public async Task<InstallationReceipt> InstallAsync(
        string destinationDirectory, bool replaceExisting = false, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var destination = DirectoryPaths.Normalize(destinationDirectory);
        if (Path.GetDirectoryName(destination) is null)
            throw new ArgumentException("The destination must have a parent directory.", nameof(destinationDirectory));
        if (File.Exists(destination) || (!replaceExisting && Directory.Exists(destination)))
            throw new IOException("The installation destination already exists.");

        using var stage = new StagedDirectory(destination);
        await using (var zip = await fetcher.FetchAsync(cancellationToken).ConfigureAwait(false))
            await ExtractAsync(zip, stage.StagingPath, cancellationToken).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        stage.Promote(replaceExisting);
        var source = fetcher.Source;
        return new(source.Artifact, source.Version, source.Name, destination);
    }

    private static async Task ExtractAsync(Stream zip, string directory, CancellationToken token)
    {
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        var paths = new HashSet<string>(DirectoryPaths.Comparer);
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            var path = entry.FullName.Replace('\\', '/');
            var isDirectory = path.EndsWith('/');
            var segments = (isDirectory ? path[..^1] : path).Split('/');
            if (segments.Any(InvalidSegment) || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw new InvalidDataException("The archive contains an unsafe entry path or symbolic link.");

            var target = Path.Combine(directory, string.Join(Path.DirectorySeparatorChar, segments));
            if (!paths.Add(target) || File.Exists(target) || (!isDirectory && Directory.Exists(target)))
                throw new InvalidDataException("The archive contains conflicting entries.");

            var parent = Path.GetDirectoryName(target)!;
            for (var ancestor = parent; !DirectoryPaths.Comparer.Equals(ancestor, directory); ancestor = Path.GetDirectoryName(ancestor)!)
            {
                if (File.Exists(ancestor))
                    throw new InvalidDataException("The archive contains conflicting entries.");
            }

            Directory.CreateDirectory(isDirectory ? target : parent);
            if (isDirectory)
                continue;

            using var content = entry.Open();
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await content.CopyToAsync(output, token).ConfigureAwait(false);
        }
    }

    private static bool InvalidSegment(string segment)
        => segment.Length == 0 || segment is "." or ".." || segment.Contains(':')
            || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || (OperatingSystem.IsWindows() && (segment.EndsWith('.') || segment.EndsWith(' ')));
}
