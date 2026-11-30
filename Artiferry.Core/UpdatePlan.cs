namespace Artiferry.Core;

public sealed class UpdatePlan
{
    internal UpdatePlan(InstallationReceipt current, ArtifactSource? target)
    {
        Current = current;
        Target = target;
    }

    public InstallationReceipt Current { get; }

    public ArtifactSource? Target { get; }

    public bool HasUpdate => Target is not null;
}
