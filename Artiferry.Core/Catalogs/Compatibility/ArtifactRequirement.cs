using System.Text.Json;
using NuGet.Versioning;

namespace Artiferry.Core;

public sealed class ArtifactRequirement
{
    internal ArtifactRequirement(
        ArtifactRequirementKind kind, JsonElement definition, string? name = null,
        string? versionRange = null, VersionRange? assemblyRange = null, IReadOnlyList<string>? anyOf = null)
    {
        Kind = kind;
        Definition = definition.Clone();
        Name = name;
        VersionRange = versionRange;
        AssemblyRange = assemblyRange;
        AnyOf = anyOf ?? Array.Empty<string>();
    }

    public ArtifactRequirementKind Kind { get; }

    public string? Name { get; }

    public string? VersionRange { get; }

    public IReadOnlyList<string> AnyOf { get; }

    internal VersionRange? AssemblyRange { get; }

    internal JsonElement Definition { get; }
}
