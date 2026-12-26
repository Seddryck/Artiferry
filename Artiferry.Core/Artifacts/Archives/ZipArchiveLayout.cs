using System.IO.Compression;

namespace Artiferry.Core;

internal static class ZipArchiveLayout
{
    internal static ZipArchive Open(Stream zip)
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

    internal static List<ArchiveEntry> ReadEntries(ZipArchive archive, CancellationToken token, bool portable = false)
    {
        var entries = new List<ArchiveEntry>();
        var comparer = portable ? StringComparer.OrdinalIgnoreCase : DirectoryPaths.Comparer;
        var paths = new Dictionary<string, bool>(comparer);
        var parents = new HashSet<string>(comparer);
        foreach (var entry in GetArchiveEntries(archive))
        {
            token.ThrowIfCancellationRequested();
            var path = entry.FullName.Replace('\\', '/');
            var isDirectory = path.EndsWith('/');
            var name = isDirectory ? path[..^1] : path;
            if (name.Split('/').Any(segment => InvalidSegment(segment, portable)) || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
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

    internal static bool InvalidSegment(string segment, bool portable)
        => segment.Length == 0 || segment is "." or ".." || segment.Contains(':')
            || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || ((portable || OperatingSystem.IsWindows()) && (segment.EndsWith('.') || segment.EndsWith(' ') || IsWindowsDeviceName(segment)))
            || (portable && segment.Any(character => char.IsControl(character) || "<>\"|?*".Contains(character)));

    private static bool IsWindowsDeviceName(string segment)
    {
        var extension = segment.IndexOf('.');
        var name = (extension < 0 ? segment : segment[..extension]).TrimEnd(' ').ToUpperInvariant();
        return name is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal)
                || name.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".Contains(name[3]));
    }

    internal sealed record ArchiveEntry(string Name, bool IsDirectory, ZipArchiveEntry Entry);
}
