namespace Artiferry.Core;

internal sealed class ArtifactSourceOptions
{
    private readonly object configurationLock = new();
    private readonly List<OciManifestValidation> validations = [];
    private string? sourceName;
    private OciRegistryClient? registryClient;

    internal void SetSource(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (configurationLock)
            sourceName = name;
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
            return new(sourceName, registryClient, validations.ToArray());
    }

    internal sealed class Configuration(string? sourceName, OciRegistryClient? registryClient, OciManifestValidation[] validations)
    {
        internal bool HasOciOptions => registryClient is not null || validations.Length > 0;

        internal ArtifactSource Resolve(ArtifactEntry entry)
        {
            var source = entry.GetSource(sourceName);
            if (source.Kind != ArtifactSourceKind.Oci)
            {
                if (registryClient is not null)
                    throw new ArgumentException("The client is incompatible with the artifact source.", nameof(source));
                if (validations.Length > 0)
                    throw new InvalidOperationException("OCI manifest validation requires an OCI source.");
            }

            return source;
        }

        internal ArtifactFetcher CreateFetcher(ArtifactSource source)
        {
            var fetcher = registryClient is null ? ArtifactFetcher.CreateDefault(source) : new ArtifactFetcher(source, registryClient);
            foreach (var validation in validations)
                fetcher.AddOciManifestValidation(validation);

            return fetcher;
        }
    }
}
