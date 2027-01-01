namespace Artiferry.Core;

public sealed class UpdatePlan
{
    internal UpdatePlan(InstallationReceipt current, ArtifactSource? target,
        IReadOnlyList<ArtifactCompatibilityResult>? rejectedCandidates = null,
        ArtifactSourceOptions.Configuration? sourceOptions = null, IArtifactMetadata? receiptMetadata = null)
    {
        Current = current;
        Target = target;
        ReceiptMetadata = receiptMetadata;
        SourceOptions = sourceOptions ?? ArtifactSourceOptions.Configuration.Default;
        RejectedCandidates = rejectedCandidates ?? Array.Empty<ArtifactCompatibilityResult>();
    }

    public InstallationReceipt Current { get; }

    public ArtifactSource? Target { get; }

    public IReadOnlyList<ArtifactCompatibilityResult> RejectedCandidates { get; }

    public bool HasUpdate => Target is not null;

    /// <summary>Returns a copy that replaces receipt metadata only when an update is applied.</summary>
    public UpdatePlan WithReceiptMetadata(IArtifactMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return new(Current, Target, RejectedCandidates, SourceOptions, metadata);
    }

    internal IArtifactMetadata? ReceiptMetadata { get; }

    internal ArtifactSourceOptions.Configuration SourceOptions { get; }
}
