namespace Artiferry.Core;

/// <summary>A catalog location with its own publisher identity and trust policy.</summary>
public sealed record CatalogFeed(CatalogSource Source, CatalogTrustPolicy Policy, bool Optional = false);
