using System.Text.Json;
using System.Text.RegularExpressions;
using NuGet.Versioning;

namespace Artiferry.Core;

internal sealed partial class CatalogDocument
{
    internal const string SchemaVersion = "1.0";

    private CatalogDocument(IReadOnlyList<ArtifactEntry> artifacts, Dictionary<string, SourceDefinition> sources, string? defaultSource)
    {
        Artifacts = artifacts;
        Sources = sources.ToDictionary(pair => pair.Key, pair => pair.Value.Kind, StringComparer.Ordinal).AsReadOnly();
        DefaultSource = defaultSource;
    }

    internal IReadOnlyList<ArtifactEntry> Artifacts { get; }

    internal IReadOnlyDictionary<string, ArtifactSourceKind> Sources { get; }

    internal string? DefaultSource { get; }

    internal static CatalogDocument Parse(ReadOnlyMemory<byte> bytes, string? directory = null)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = RequireKind(document.RootElement, JsonValueKind.Object, "catalog");
        if (Text(root, "schemaVersion") != SchemaVersion)
            throw new NotSupportedException("The catalog schema version is unsupported.");

        var sources = new Dictionary<string, SourceDefinition>(StringComparer.Ordinal);
        foreach (var property in Property(root, "sources", JsonValueKind.Object).EnumerateObject())
        {
            var source = ReadSource(RequireKind(property.Value, JsonValueKind.Object, "source"), directory);
            if (string.IsNullOrWhiteSpace(property.Name) || !sources.TryAdd(property.Name, source))
                throw new InvalidDataException("Source names must be nonempty and unique.");
        }

        var defaultSource = root.TryGetProperty("defaultSource", out _) ? Text(root, "defaultSource") : null;
        if (defaultSource is not null && !sources.ContainsKey(defaultSource))
            throw new InvalidDataException("The catalog defaultSource is undefined.");

        var artifacts = new List<ArtifactEntry>();
        var identities = new HashSet<(string, string)>();
        foreach (var item in Property(root, "artifacts", JsonValueKind.Array).EnumerateArray())
        {
            var entry = ReadArtifact(RequireKind(item, JsonValueKind.Object, "artifact entry"), sources, defaultSource);
            if (!identities.Add((entry.Artifact, entry.Version)))
                throw new InvalidDataException("A catalog contains a duplicate artifact and version pair.");
            artifacts.Add(entry);
        }

        return new(artifacts.AsReadOnly(), sources, defaultSource);
    }

    private static ArtifactEntry ReadArtifact(JsonElement item, Dictionary<string, SourceDefinition> sources, string? defaultSource)
    {
        var id = Text(item, "artifact");
        var version = Text(item, "version");
        var digests = Property(item, "digests", JsonValueKind.Object);
        var archiveDigest = Digest(digests, "archive");
        var manifestDigest = digests.TryGetProperty("manifest", out _) ? Digest(digests, "manifest") : null;
        var metadata = item.TryGetProperty("metadata", out var value)
            ? RequireKind(value, JsonValueKind.Object, "metadata").Clone()
            : (JsonElement?)null;
        var locations = new List<ArtifactSource>();
        foreach (var (name, source) in sources)
        {
            if (source.Kind == ArtifactSourceKind.Oci && manifestDigest is null)
                continue;

            var path = TemplateVariable().Replace(source.Template, match => match.Value switch
            {
                "{id}" => PathComponent(id),
                "{version}" => PathComponent(version),
                "{manifestDigest}" => manifestDigest ?? throw new InvalidDataException("A manifest digest is required."),
                _ => throw new InvalidDataException("A source template contains an unknown variable."),
            });
            locations.Add(new(name, source.Kind, id, version, archiveDigest, Resolve(source, path, manifestDigest),
                source.Kind == ArtifactSourceKind.Oci ? manifestDigest : null));
        }

        return new(id, version, archiveDigest, metadata, locations, defaultSource, ReadRequirements(item));
    }

    private static IReadOnlyList<ArtifactRequirement> ReadRequirements(JsonElement item)
    {
        if (!item.TryGetProperty("requires", out var array))
            return Array.Empty<ArtifactRequirement>();

        var requirements = new List<ArtifactRequirement>();
        foreach (var value in RequireKind(array, JsonValueKind.Array, "requires").EnumerateArray())
        {
            var definition = RequireKind(value, JsonValueKind.Object, "requirement");
            var kind = Text(definition, "type") switch
            {
                "dotnet-assembly" => ArtifactRequirementKind.DotNetAssembly,
                "dotnet-tfm" => ArtifactRequirementKind.DotNetTargetFramework,
                "dotnet-rid" => ArtifactRequirementKind.DotNetRuntimeIdentifier,
                _ => throw new InvalidDataException("The catalog contains an unsupported artifact requirement."),
            };

            if (kind == ArtifactRequirementKind.DotNetAssembly)
            {
                var version = Text(definition, "version");
                if (!VersionRange.TryParse(version, allowFloating: false, out var range))
                    throw new InvalidDataException("An assembly requirement has an invalid version range.");

                requirements.Add(new(kind, definition, Text(definition, "name"), version, range));
                continue;
            }

            var choices = Property(definition, "anyOf", JsonValueKind.Array).EnumerateArray()
                .Select(choice => RequireKind(choice, JsonValueKind.String, "anyOf choice").GetString()!).ToArray();
            if (choices.Length == 0 || choices.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException("An anyOf requirement needs at least one nonempty choice.");

            requirements.Add(new(kind, definition, anyOf: Array.AsReadOnly(choices)));
        }

        return requirements.AsReadOnly();
    }

    private static SourceDefinition ReadSource(JsonElement source, string? directory)
    {
        var kind = Text(source, "type") switch
        {
            "https-zip" => ArtifactSourceKind.HttpsZip,
            "oci" => ArtifactSourceKind.Oci,
            "file-zip" => ArtifactSourceKind.FileZip,
            _ => throw new InvalidDataException("A catalog source has an unsupported type."),
        };
        var location = Text(source, "base");
        var template = Text(source, "template");
        if (kind == ArtifactSourceKind.HttpsZip)
        {
            if (!TryHttpsBase(location, out var uri))
                throw new InvalidDataException("An HTTPS source requires a valid HTTPS base URL.");
            location = uri.AbsoluteUri.TrimEnd('/') + "/";
        }
        else if (kind == ArtifactSourceKind.Oci)
        {
            if (!TryHttpsBase("https://" + location, out var uri)
                || !string.Equals(location.TrimEnd('/'), uri.Authority + uri.AbsolutePath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
                || (uri.AbsolutePath != "/" && !RepositoryPath().IsMatch(uri.AbsolutePath.Trim('/'))))
                throw new InvalidDataException("An OCI source requires a registry and optional repository prefix.");
            location = location.TrimEnd('/');
        }
        else
        {
            if (!Path.IsPathFullyQualified(location) && (directory is null || Path.IsPathRooted(location)))
                throw new InvalidDataException("A relative file-zip base requires a file catalog.");

            try
            {
                location = Path.IsPathFullyQualified(location) ? Path.GetFullPath(location) : Path.GetFullPath(location, directory!);
            }
            catch (ArgumentException exception)
            {
                throw new InvalidDataException("A file-zip base has an invalid path.", exception);
            }
        }

        return new(kind, location, template);
    }

    private static string Resolve(SourceDefinition source, string path, string? manifestDigest)
    {
        if (source.Kind == ArtifactSourceKind.Oci)
        {
            var separator = path.IndexOf('@');
            if (separator <= 0 || !RepositoryPath().IsMatch(path[..separator]) || path[(separator + 1)..] != manifestDigest)
                throw new InvalidDataException("An OCI template must resolve to a repository and pinned manifest digest.");
            return source.Base + "/" + path[..separator];
        }

        if (!RelativeZipPath().IsMatch(path) || path.Split('/').Any(segment => segment is "." or ".."))
            throw new InvalidDataException("A ZIP template must resolve to a relative archive path.");

        return source.Kind == ArtifactSourceKind.FileZip
            ? Path.GetFullPath(path, source.Base)
            : new Uri(new Uri(source.Base), path).AbsoluteUri;
    }

    private static bool TryHttpsBase(string value, out Uri uri)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var candidate)
            && candidate.Scheme == Uri.UriSchemeHttps && candidate.UserInfo.Length == 0
            && candidate.Query.Length == 0 && candidate.Fragment.Length == 0)
        {
            uri = candidate;
            return true;
        }

        uri = null!;
        return false;
    }

    internal static bool IsPathComponent(string value)
        => TemplateComponent().IsMatch(value) && value is not ("." or "..");

    private static string PathComponent(string value)
        => IsPathComponent(value)
            ? value : throw new InvalidDataException("An artifact ID or version is invalid in a source path.");

    internal static bool IsSha256Digest(string? value)
        => value is { Length: 71 } && value.StartsWith("sha256:", StringComparison.Ordinal) && value[7..].All(Uri.IsHexDigit);

    private static string Digest(JsonElement parent, string name)
    {
        var value = Text(parent, name);
        if (!IsSha256Digest(value))
            throw new InvalidDataException($"The {name} digest must be a SHA-256 digest.");
        return value.ToLowerInvariant();
    }

    private static string Text(JsonElement parent, string name)
    {
        var value = Property(parent, name, JsonValueKind.String).GetString()!;
        return !string.IsNullOrWhiteSpace(value)
            ? value : throw new InvalidDataException($"The {name} field must not be empty.");
    }

    private static JsonElement Property(JsonElement element, string name, JsonValueKind kind)
        => element.TryGetProperty(name, out var value)
            ? RequireKind(value, kind, name)
            : throw new InvalidDataException($"The catalog is missing the {name} field.");

    private static JsonElement RequireKind(JsonElement element, JsonValueKind kind, string name)
        => element.ValueKind == kind
            ? element : throw new InvalidDataException($"The {name} field must be a JSON {kind}.");

    [GeneratedRegex(@"\{[^{}]*\}", RegexOptions.CultureInvariant)]
    private static partial Regex TemplateVariable();

    [GeneratedRegex(@"\A[A-Za-z0-9._~+\-]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex TemplateComponent();

    [GeneratedRegex(@"\A[A-Za-z0-9._~+\-]+(?:/[A-Za-z0-9._~+\-]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex RelativeZipPath();

    [GeneratedRegex(@"\A[a-z0-9]+(?:(?:[._]|__|-+)[a-z0-9]+)*(?:/[a-z0-9]+(?:(?:[._]|__|-+)[a-z0-9]+)*)*\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex RepositoryPath();

    private sealed record SourceDefinition(ArtifactSourceKind Kind, string Base, string Template);
}
