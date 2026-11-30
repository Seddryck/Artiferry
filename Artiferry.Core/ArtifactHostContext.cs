using System.Collections.ObjectModel;
using System.Reflection;

namespace Artiferry.Core;

public sealed class ArtifactHostContext
{
    public ArtifactHostContext(string targetFramework, string runtimeIdentifier, IEnumerable<AssemblyName> assemblies)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetFramework);
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeIdentifier);
        ArgumentNullException.ThrowIfNull(assemblies);

        TargetFramework = targetFramework;
        RuntimeIdentifier = runtimeIdentifier;
        var identities = new Dictionary<string, List<Version>>(StringComparer.OrdinalIgnoreCase);
        foreach (var assembly in assemblies)
        {
            if (assembly is null || string.IsNullOrWhiteSpace(assembly.Name) || assembly.Version is not { } version)
                throw new ArgumentException("Supply an assembly simple name and version for each available assembly.", nameof(assemblies));

            if (!identities.TryGetValue(assembly.Name, out var versions))
            {
                versions = [];
                identities.Add(assembly.Name, versions);
            }

            versions.Add(version);
        }

        Assemblies = new ReadOnlyDictionary<string, IReadOnlyList<Version>>(identities.ToDictionary(
            identity => identity.Key, identity => (IReadOnlyList<Version>)identity.Value.AsReadOnly(), StringComparer.OrdinalIgnoreCase));
    }

    public string TargetFramework { get; }

    public string RuntimeIdentifier { get; }

    public IReadOnlyDictionary<string, IReadOnlyList<Version>> Assemblies { get; }
}
