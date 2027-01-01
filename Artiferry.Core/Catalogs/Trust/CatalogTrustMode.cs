using System.Text.Json.Serialization;

namespace Artiferry.Core;

[JsonConverter(typeof(JsonStringEnumConverter<CatalogTrustMode>))]
public enum CatalogTrustMode
{
    PinnedSha256,
    Signed,
    Unsigned,
}
