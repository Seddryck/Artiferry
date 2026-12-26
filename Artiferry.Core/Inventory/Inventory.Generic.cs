namespace Artiferry.Core;

/// <summary>Reads receipt metadata as the application's configured type.</summary>
public sealed class Inventory<TMetadata>(string inventoryPath)
    : Inventory(inventoryPath, typeof(TMetadata))
    where TMetadata : IArtifactMetadata
{
    /// <summary>Opens a local inventory and validates receipts using the configured metadata type.</summary>
    public new static Task<Inventory<TMetadata>> OpenAsync(
        string inventoryPath, CancellationToken cancellationToken = default)
        => Inventory.OpenAsync<TMetadata>(inventoryPath, cancellationToken);
}
