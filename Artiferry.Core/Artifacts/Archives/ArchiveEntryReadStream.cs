using System.IO.Compression;

namespace Artiferry.Core;

internal sealed class ArchiveEntryReadStream : Stream
{
    private readonly Stream input;
    private readonly string name;

    internal ArchiveEntryReadStream(ZipArchiveEntry entry, string name)
    {
        this.name = name;
        try
        {
            input = entry.Open();
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException)
        {
            throw InvalidEntry(exception);
        }
    }

    public override bool CanRead => input.CanRead;

    public override bool CanSeek => input.CanSeek;

    public override bool CanWrite => false;

    public override long Length => input.Length;

    public override long Position
    {
        get => input.Position;
        set => input.Position = value;
    }

    public override void Flush() { }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        try
        {
            return input.Read(buffer);
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException)
        {
            throw InvalidEntry(exception);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        try
        {
            return await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException)
        {
            throw InvalidEntry(exception);
        }
    }

    public override long Seek(long offset, SeekOrigin origin) => input.Seek(offset, origin);

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            input.Dispose();
        base.Dispose(disposing);
    }

    private ArtifactArchiveException InvalidEntry(Exception exception)
        => new(ArtifactArchiveError.InvalidZip, "A ZIP archive entry could not be decoded.", name, exception);
}
