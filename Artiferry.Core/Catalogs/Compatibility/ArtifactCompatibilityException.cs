namespace Artiferry.Core;

public sealed class ArtifactCompatibilityException(ArtifactCompatibilityResult compatibility)
    : InvalidOperationException(
        $"Compatibility check failed for artifact '{compatibility.Artifact.Artifact}' version '{compatibility.Artifact.Version}'. "
        + string.Join(" ", compatibility.Diagnostics.Select(diagnostic => diagnostic.Message)))
{
    public ArtifactCompatibilityResult Compatibility { get; } = compatibility;
}
