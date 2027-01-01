namespace Artiferry.Core;

/// <summary>Checks an installation's receipt and files. Dispose opened streams within the callback.</summary>
public delegate ValueTask<IReadOnlyList<ArtifactViolation>> InstallationValidation(
    InstallationReceipt receipt, IReadOnlyList<ArtifactFile> files, CancellationToken cancellationToken);
