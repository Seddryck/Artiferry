namespace Artiferry.Core.Testing;

internal sealed class TestDirectory : IDisposable
{
    internal string Path { get; } = Directory.CreateTempSubdirectory("Artiferry-").FullName;

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
