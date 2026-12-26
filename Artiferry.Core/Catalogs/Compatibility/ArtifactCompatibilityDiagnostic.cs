namespace Artiferry.Core;

public sealed record ArtifactCompatibilityDiagnostic(
    ArtifactRequirement Requirement, ArtifactCompatibilityDiagnosticCode Code, string Message);
