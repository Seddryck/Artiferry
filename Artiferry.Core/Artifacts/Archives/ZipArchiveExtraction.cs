using ArchiveEntry = Artiferry.Core.ZipArchiveLayout.ArchiveEntry;

namespace Artiferry.Core;

internal static class ZipArchiveExtraction
{
    internal static async Task ExtractAsync(IEnumerable<ArchiveEntry> entries, string directory, CancellationToken token)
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
}
