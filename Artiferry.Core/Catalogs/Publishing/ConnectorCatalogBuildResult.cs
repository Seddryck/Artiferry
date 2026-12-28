namespace Artiferry.Core;

/// <summary>The paths and connector version count of a published snapshot.</summary>
public sealed record ConnectorCatalogBuildResult(string CatalogPath, string SignaturePath, int ArtifactCount)
{
    public CatalogPublication? Publication { get; internal init; }
}
