using System.Text.Json.Serialization;

namespace Artiferry.Core;

public sealed record InstallationReceipt(
    [property: JsonPropertyName("artifact")] string Artifact,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("directory")] string Directory)
{
    [JsonPropertyName("metadata")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IArtifactMetadata? Metadata { get; init; }

    internal bool MatchesInstallation(InstallationReceipt? other)
        => other is not null && Artifact == other.Artifact && Version == other.Version && Source == other.Source
            && DirectoryPaths.Comparer.Equals(Directory, other.Directory);
}
