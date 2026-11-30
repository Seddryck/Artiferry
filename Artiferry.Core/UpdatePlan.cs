namespace Artiferry.Core;

public sealed class UpdatePlan
{
    internal UpdatePlan(InstallationReceipt current, ArtifactSource? target,
        IReadOnlyList<ArtifactCompatibilityResult>? rejectedCandidates = null)
    {
        Current = current;
        Target = target;
        RejectedCandidates = rejectedCandidates ?? Array.Empty<ArtifactCompatibilityResult>();
    }

    public InstallationReceipt Current { get; }

    public ArtifactSource? Target { get; }

    public IReadOnlyList<ArtifactCompatibilityResult> RejectedCandidates { get; }

    public bool HasUpdate => Target is not null;
}
