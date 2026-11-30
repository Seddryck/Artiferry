namespace Artiferry.Core;

public sealed class ArtifactValidationException : Exception
{
    internal ArtifactValidationException(List<ArtifactViolation> violations)
        : base("Artifact validation failed:" + Environment.NewLine + string.Join(Environment.NewLine, violations.Select(Describe)))
    {
        Violations = violations.AsReadOnly();
    }

    public IReadOnlyList<ArtifactViolation> Violations { get; }

    private static string Describe(ArtifactViolation violation)
        => violation.FileName is { } file
            ? $"- {violation.Code} ({file}): {violation.Message}"
            : $"- {violation.Code}: {violation.Message}";
}
