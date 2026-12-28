namespace Artiferry.Core;

public sealed record CatalogSignatureVerification(CatalogSignatureStatus Status, string? KeyId = null)
{
    public bool IsValid => Status == CatalogSignatureStatus.Valid;

    /// <summary>Gets the authenticated claims only after successful v2 verification.</summary>
    /// <value>The verified snapshot identity or null.</value>
    public VerifiedCatalogClaims? Claims { get; internal init; }
}
