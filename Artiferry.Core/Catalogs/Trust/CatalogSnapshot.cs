namespace Artiferry.Core;

/// <summary>A catalog and the provenance of the exact bytes used to open it.</summary>
public sealed record CatalogSnapshot(Catalog Catalog, CatalogProvenance Provenance);
