namespace Artiferry.Core;

public sealed record CatalogInspection(
    CatalogSource Source,
    CatalogInspectionStatus Status,
    CatalogIntegrity Integrity,
    CatalogDiagnosticCode? DiagnosticCode = null,
    string? FormatVersion = null,
    int? ArtifactCount = null);
