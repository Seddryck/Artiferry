using System.Text.Json.Serialization;

namespace Artiferry.Core;

public sealed record InstallationReceipt(
    [property: JsonPropertyName("artifact")] string Artifact,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("directory")] string Directory);
