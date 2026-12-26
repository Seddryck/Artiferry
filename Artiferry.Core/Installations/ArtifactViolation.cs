namespace Artiferry.Core;

public sealed record ArtifactViolation(string Code, string Message, string? FileName = null);
