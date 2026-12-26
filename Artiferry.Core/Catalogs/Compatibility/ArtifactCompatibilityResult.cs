namespace Artiferry.Core;

public sealed class ArtifactCompatibilityResult
{
    internal ArtifactCompatibilityResult(ArtifactEntry artifact, List<ArtifactCompatibilityDiagnostic> diagnostics)
    {
        Artifact = artifact;
        Diagnostics = diagnostics.AsReadOnly();
    }

    public ArtifactEntry Artifact { get; }

    public bool IsCompatible => Diagnostics.Count == 0;

    public IReadOnlyList<ArtifactCompatibilityDiagnostic> Diagnostics { get; }
}
