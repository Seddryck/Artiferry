using NuGet.Versioning;

namespace Artiferry.Core;

internal readonly record struct ArtifactVersionConstraints(VersionRange? Range, UpdatePolicy Policy)
{
    internal ArtifactVersionConstraints WithRange(string versionRange)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(versionRange);
        if (!VersionRange.TryParse(versionRange, allowFloating: false, out var range))
            throw new ArgumentException("Supply a valid NuGet version interval.", nameof(versionRange));

        return this with { Range = range };
    }

    internal ArtifactVersionConstraints WithPolicy(UpdatePolicy policy)
    {
        if (!Enum.IsDefined(policy))
            throw new ArgumentOutOfRangeException(nameof(policy));

        return this with { Policy = policy };
    }

    internal bool AllowsStable(Version candidate, Version? installed = null)
        => (Range is null || Range.Satisfies(new NuGetVersion(candidate)))
            && (installed is null || WithinPolicy(candidate, installed));

    internal void CheckExact(string target, string? installed)
    {
        if (Range is not null && (!NuGetVersion.TryParse(target, out var exact) || !Range.Satisfies(exact)))
            throw new InvalidOperationException($"Target version '{target}' does not satisfy the requested range {Range}.");

        if (installed is null || Policy == UpdatePolicy.Major || installed == target)
            return;

        if (Catalog.ParseArtifactVersion(installed, out _) is not { } current
            || Catalog.ParseArtifactVersion(target, out _) is not { } candidate || !WithinPolicy(candidate, current))
            throw new InvalidOperationException($"Target version '{target}' conflicts with the {Policy} policy for installed version '{installed}'.");
    }

    private bool WithinPolicy(Version candidate, Version installed)
        => Policy switch
        {
            UpdatePolicy.Major => true,
            UpdatePolicy.Minor => candidate.Major == installed.Major,
            UpdatePolicy.Patch => candidate.Major == installed.Major && candidate.Minor == installed.Minor,
            UpdatePolicy.Pinned => false,
            _ => throw new InvalidOperationException("Unknown update policy."),
        };
}
