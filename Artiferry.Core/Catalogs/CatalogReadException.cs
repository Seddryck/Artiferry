namespace Artiferry.Core;

public sealed class CatalogReadException(CatalogInspection inspection)
    : IOException($"Catalog read failed: {inspection.DiagnosticCode}.")
{
    public CatalogInspection Inspection { get; } = inspection;
}
