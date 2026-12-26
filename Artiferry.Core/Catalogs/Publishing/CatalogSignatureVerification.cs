namespace Artiferry.Core;

public sealed record CatalogSignatureVerification(CatalogSignatureStatus Status, string? KeyId = null)
{
    public bool IsValid => Status == CatalogSignatureStatus.Valid;
}
