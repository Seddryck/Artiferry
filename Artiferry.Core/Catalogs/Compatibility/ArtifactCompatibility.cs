using NuGet.Versioning;

namespace Artiferry.Core;

public static class ArtifactCompatibility
{
    public static ArtifactCompatibilityResult Evaluate(ArtifactEntry artifact, ArtifactHostContext? hostContext)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        var diagnostics = new List<ArtifactCompatibilityDiagnostic>();
        foreach (var requirement in artifact.Requirements)
        {
            var diagnostic = hostContext is null
                ? new ArtifactCompatibilityDiagnostic(requirement, ArtifactCompatibilityDiagnosticCode.HostContextRequired,
                    "Provide a host context to evaluate this requirement.")
                : EvaluateRequirement(requirement, hostContext);

            if (diagnostic is not null)
                diagnostics.Add(diagnostic);
        }

        return new(artifact, diagnostics);
    }

    private static ArtifactCompatibilityDiagnostic? EvaluateRequirement(ArtifactRequirement requirement, ArtifactHostContext host)
        => requirement.Kind switch
        {
            ArtifactRequirementKind.DotNetAssembly => CheckAssembly(requirement, host),
            ArtifactRequirementKind.DotNetTargetFramework when !requirement.AnyOf.Contains(host.TargetFramework, StringComparer.Ordinal)
                => new(requirement, ArtifactCompatibilityDiagnosticCode.TargetFrameworkMismatch,
                    $"Host target framework '{host.TargetFramework}' must match one of: {string.Join(", ", requirement.AnyOf)}."),
            ArtifactRequirementKind.DotNetRuntimeIdentifier when !requirement.AnyOf.Contains(host.RuntimeIdentifier, StringComparer.Ordinal)
                => new(requirement, ArtifactCompatibilityDiagnosticCode.RuntimeIdentifierMismatch,
                    $"Host runtime identifier '{host.RuntimeIdentifier}' must match one of: {string.Join(", ", requirement.AnyOf)}."),
            _ => null,
        };

    private static ArtifactCompatibilityDiagnostic? CheckAssembly(ArtifactRequirement requirement, ArtifactHostContext host)
    {
        if (!host.Assemblies.TryGetValue(requirement.Name!, out var versions))
        {
            return new(requirement, ArtifactCompatibilityDiagnosticCode.AssemblyMissing,
                $"The host does not provide assembly '{requirement.Name}'.");
        }

        return versions.Any(version => requirement.AssemblyRange!.Satisfies(new NuGetVersion(version)))
            ? null
            : new(requirement, ArtifactCompatibilityDiagnosticCode.AssemblyVersionOutOfRange,
                $"Assembly '{requirement.Name}' requires version {requirement.VersionRange}. Host provides: {string.Join(", ", versions)}.");
    }
}
