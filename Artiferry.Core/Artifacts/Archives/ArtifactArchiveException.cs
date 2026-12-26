namespace Artiferry.Core;

/// <summary>A failure in the ZIP archive or its expected digest.</summary>
public sealed class ArtifactArchiveException : IOException
{
    internal ArtifactArchiveException(ArtifactArchiveError code, string message, string? fileName = null, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
        FileName = fileName;
    }

    public ArtifactArchiveError Code { get; }

    public string? FileName { get; }
}
