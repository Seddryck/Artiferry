namespace Artiferry.Core;

/// <summary>A file in a verified ZIP or installed directory. Open and dispose streams within the validation callback.</summary>
public sealed record ArtifactFile(string Name, Func<Stream> OpenRead);
