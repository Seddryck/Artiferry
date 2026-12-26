namespace Artiferry.Core;

public sealed class UpdatePlan
{
    internal UpdatePlan(InstallationReceipt current, ArtifactSource? target,
        IReadOnlyList<ArtifactCompatibilityResult>? rejectedCandidates = null,
        ArtifactSourceOptions.Configuration? sourceOptions = null)
    {
        Current = current;
        Target = target;
        SourceOptions = target is not null && sourceOptions?.HasOciOptions == true ? sourceOptions : null;
        RejectedCandidates = rejectedCandidates ?? Array.Empty<ArtifactCompatibilityResult>();
    }

    public InstallationReceipt Current { get; }

    public ArtifactSource? Target { get; }

    public IReadOnlyList<ArtifactCompatibilityResult> RejectedCandidates { get; }

    public bool HasUpdate => Target is not null;

    internal ArtifactSourceOptions.Configuration? SourceOptions { get; }
}
