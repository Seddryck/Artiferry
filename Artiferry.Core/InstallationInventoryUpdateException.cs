namespace Artiferry.Core;

public sealed class InstallationInventoryUpdateException(InstallationReceipt receipt, Exception innerException)
    : IOException("Installation succeeded, but the inventory receipt could not be saved.", innerException)
{
    public InstallationReceipt Receipt { get; } = receipt;
}
