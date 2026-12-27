using System.Text.Json;

namespace Artiferry.Core;

internal sealed class ArtifactSourceOptions
{
    private readonly object configurationLock = new();
    private readonly List<OciManifestValidation> validations = [];
    private string? sourceName;
    private HttpClient? httpClient;
    private OciRegistryClient? registryClient;

    internal static OciManifestValidation CreateManifestValidation(Func<JsonElement, bool> predicate, string code, string message)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        return (manifest, _) => ValueTask.FromResult<IReadOnlyList<ArtifactViolation>>(
            predicate(manifest) ? [] : [new ArtifactViolation(code, message)]);
    }

    internal static void RequireClientKind(ArtifactSource source, ArtifactSourceKind kind)
    {
        if (source.Kind != kind)
            throw new ArgumentException("The client is incompatible with the artifact source.", nameof(source));
    }

    internal static void RequireManifestSource(ArtifactSource source)
    {
        if (source.Kind != ArtifactSourceKind.Oci)
            throw new InvalidOperationException("OCI manifest validation requires an OCI source.");
    }

    internal void SetSource(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (configurationLock)
            sourceName = name;
    }

    internal void SetHttpClient(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        lock (configurationLock)
            httpClient = client;
    }

    internal void SetRegistryClient(OciRegistryClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        lock (configurationLock)
            registryClient = client;
    }

    internal void AddManifestValidation(OciManifestValidation validation)
    {
        ArgumentNullException.ThrowIfNull(validation);
        lock (configurationLock)
            validations.Add(validation);
    }

    internal Configuration Capture()
    {
        lock (configurationLock)
            return new(sourceName, httpClient, registryClient, validations.ToArray());
    }

    internal sealed class Configuration(string? sourceName, HttpClient? httpClient, OciRegistryClient? registryClient,
        OciManifestValidation[] validations)
    {
        internal static Configuration Default { get; } = new(null, null, null, []);

        internal ArtifactSource Resolve(ArtifactEntry entry)
        {
            var source = entry.GetSource(sourceName);
            if (httpClient is not null)
                RequireClientKind(source, ArtifactSourceKind.HttpsZip);
            if (registryClient is not null)
                RequireClientKind(source, ArtifactSourceKind.Oci);
            if (validations.Length > 0)
                RequireManifestSource(source);

            return source;
        }

        internal ArtifactFetcher Bind(ArtifactSource source, Func<ArtifactSource, ArtifactFetcher> factory)
        {
            var fetcher = source.Kind switch
            {
                ArtifactSourceKind.HttpsZip when httpClient is not null => new ArtifactFetcher(source, httpClient),
                ArtifactSourceKind.Oci when registryClient is not null => new ArtifactFetcher(source, registryClient),
                ArtifactSourceKind.Oci when validations.Length > 0 => ArtifactFetcher.CreateDefault(source),
                _ => factory(source),
            };
            if (!ReferenceEquals(fetcher?.Source, source))
                throw new InvalidOperationException("The fetcher must use the selected artifact source.");

            foreach (var validation in validations)
                fetcher.AddOciManifestValidation(validation);

            return fetcher;
        }
    }
}
