namespace Artiferry.Core;

/// <summary>A file in the verified ZIP. Open and dispose its streams within the validation callback.</summary>
public sealed record ArtifactFile(string Name, Func<Stream> OpenRead);
