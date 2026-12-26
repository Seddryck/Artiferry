using System.Text.Json;
using NuGet.Versioning;

namespace Artiferry.Core;

internal sealed record ConnectorPackManifest(
    string Provider, string Version, IReadOnlyDictionary<string, JsonElement> Metadata, IReadOnlyList<object> Requirements)
{
    private const string FileName = "provider-pack.json";

    internal static async Task<ConnectorPackManifest> ReadAsync(Stream zip, CancellationToken token)
    {
        using var archive = ZipArchiveLayout.Open(zip);
        var entries = ZipArchiveLayout.ReadEntries(archive, token, portable: true)
            .Where(entry => !entry.IsDirectory).ToDictionary(entry => entry.Name, StringComparer.Ordinal);
        if (!entries.TryGetValue(FileName, out var manifest))
            throw new InvalidDataException($"The archive is missing the root {FileName} manifest.");

        ConnectorPackManifest definition;
        try
        {
            using var stream = new ArchiveEntryReadStream(manifest.Entry, manifest.Name);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            definition = ReadDefinition(document.RootElement, entries);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"The {FileName} manifest contains invalid JSON.", exception);
        }

        await ZipEntryIntegrity.VerifyAsync(entries.Values, token).ConfigureAwait(false);
        return definition;
    }

    private static ConnectorPackManifest ReadDefinition(
        JsonElement manifest, Dictionary<string, ZipArchiveLayout.ArchiveEntry> files)
    {
        if (manifest.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"The {FileName} manifest must be a JSON object.");

        var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var metadata = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in manifest.EnumerateObject())
        {
            if (!fields.Add(property.Name))
                throw new InvalidDataException($"The {FileName} manifest contains a duplicate '{property.Name}' field.");

            if (!IsDistributionField(property.Name))
                metadata.Add(property.Name, property.Value.Clone());
        }

        var provider = Text(manifest, "provider");
        var version = Text(manifest, "version");
        if (!SafeComponent(provider))
            throw new InvalidDataException("The connector provider is not a portable catalog artifact ID.");
        if (!SafeComponent(version) || !NuGetVersion.TryParse(version, out _))
            throw new InvalidDataException("The connector version is not a valid portable package version.");

        var assembly = Text(manifest, "assembly");
        var driver = Text(manifest, "driver");
        var driverAssembly = OptionalText(manifest, "driverAssembly") ?? driver + ".dll";
        var implementations = Strings(manifest, "implementationAssemblies", required: true);
        _ = Strings(manifest, "aliases", required: false);
        foreach (var path in implementations.Append(assembly).Append(driverAssembly))
        {
            var name = path.Replace('\\', '/');
            if (name.Split('/').Any(segment => ZipArchiveLayout.InvalidSegment(segment, portable: true)))
                throw new InvalidDataException($"The connector manifest declares an unsafe assembly path '{path}'.");
            if (!files.ContainsKey(name))
                throw new InvalidDataException($"The archive is missing the declared assembly '{name}'.");
        }

        ValidateDatabases(manifest);
        return new(provider, version, metadata, ReadRequirements(manifest));
    }

    private static List<object> ReadRequirements(JsonElement manifest)
    {
        var requirements = new List<object>();
        var api = Text(manifest, "dubUrlApiRange");
        if (api != "*")
        {
            var version = System.Version.TryParse(api, out _) ? $"[{api}]" : api;
            if (!VersionRange.TryParse(version, allowFloating: false, out _))
                throw new InvalidDataException("The connector dubUrlApiRange must be '*', an exact version, or a NuGet version range.");

            requirements.Add(new { type = "dotnet-assembly", name = "DubUrl.Core", version });
        }

        var frameworks = Strings(manifest, "targetFrameworks", required: true);
        requirements.Add(new { type = "dotnet-tfm", anyOf = frameworks.Select(value => value.ToLowerInvariant()) });
        var rids = Strings(manifest, "runtimeIdentifiers", required: false);
        if (rids.Length != 0)
            requirements.Add(new { type = "dotnet-rid", anyOf = rids.Select(value => value.ToLowerInvariant()) });

        return requirements;
    }

    private static void ValidateDatabases(JsonElement manifest)
    {
        if (!manifest.TryGetProperty("databases", out var databases)
            || databases.ValueKind != JsonValueKind.Array || databases.GetArrayLength() == 0)
            throw new InvalidDataException("Connector metadata 'databases' must be a nonempty array.");

        foreach (var database in databases.EnumerateArray())
        {
            if (database.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("A connector database must be a JSON object.");

            _ = Text(database, "name");
            _ = Strings(database, "schemes", required: true);
        }
    }

    private static string[] Strings(JsonElement manifest, string name, bool required)
    {
        if (!manifest.TryGetProperty(name, out var array) && !required)
            return [];

        if (array.ValueKind != JsonValueKind.Array || (required && array.GetArrayLength() == 0))
            throw new InvalidDataException($"Connector metadata '{name}' must be an array of nonempty strings.");

        return array.EnumerateArray().Select(value => ReadText(value, name)).ToArray();
    }

    private static string Text(JsonElement manifest, string name)
        => ReadText(manifest.TryGetProperty(name, out var value) ? value : default, name);

    private static string? OptionalText(JsonElement manifest, string name)
        => manifest.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? ReadText(value, name) : null;

    private static string ReadText(JsonElement value, string name)
        => value.ValueKind == JsonValueKind.String && value.GetString() is { } text && !string.IsNullOrWhiteSpace(text)
            ? text : throw new InvalidDataException($"Connector metadata '{name}' must be a nonempty string.");

    private static bool SafeComponent(string value)
        => CatalogDocument.IsPathComponent(value) && !ZipArchiveLayout.InvalidSegment(value, portable: true);

    private static bool IsDistributionField(string name)
        => name.Equals("downloadUri", StringComparison.OrdinalIgnoreCase)
            || name.Equals("sha256", StringComparison.OrdinalIgnoreCase)
            || name.Equals("catalogProvenance", StringComparison.OrdinalIgnoreCase);
}
