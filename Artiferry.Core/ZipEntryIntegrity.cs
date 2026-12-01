using System.Buffers;

namespace Artiferry.Core;

internal static class ZipEntryIntegrity
{
    private static readonly uint[] CrcTable = CreateCrcTable();

    internal static async Task VerifyAsync(IEnumerable<ZipArchiveLayout.ArchiveEntry> entries, CancellationToken token)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                using var input = new ArchiveEntryReadStream(entry.Entry, entry.Name);
                uint crc = uint.MaxValue;
                long length = 0;
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
                {
                    length += read;
                    if (length > entry.Entry.Length)
                        break;

                    crc = UpdateCrc(crc, buffer.AsSpan(0, read));
                }

                if (length != entry.Entry.Length || ~crc != entry.Entry.Crc32)
                {
                    throw new ArtifactArchiveException(ArtifactArchiveError.InvalidZip,
                        "A ZIP archive entry does not match its declared size or CRC-32.", entry.Name);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
            crc = (crc >> 8) ^ CrcTable[(byte)(crc ^ value)];

        return crc;
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint value = 0; value < table.Length; value++)
        {
            var crc = value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0u);

            table[value] = crc;
        }

        return table;
    }
}
