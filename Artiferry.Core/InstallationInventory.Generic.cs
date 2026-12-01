namespace Artiferry.Core;

/// <summary>Reads receipt metadata as the application's configured type.</summary>
public sealed class InstallationInventory<TMetadata>(string inventoryPath)
    : InstallationInventory(inventoryPath, typeof(TMetadata))
    where TMetadata : IArtifactMetadata
{
}
