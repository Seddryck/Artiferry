namespace Artiferry.Core;

public delegate ValueTask<IReadOnlyList<ArtifactViolation>> ArtifactValidation(
    IReadOnlyList<ArtifactFile> files, CancellationToken cancellationToken);
