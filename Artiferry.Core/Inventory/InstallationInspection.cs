namespace Artiferry.Core;

/// <summary>The result of inspecting one recorded installation without changing it.</summary>
public sealed record InstallationInspection(
    InstallationReceipt Receipt, InstallationStatus Status, IReadOnlyList<ArtifactViolation> Violations);
