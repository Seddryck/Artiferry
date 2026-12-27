using System.Diagnostics.CodeAnalysis;

namespace Artiferry.Core;

public sealed class Catalog
{
    private readonly Dictionary<string, IReadOnlyList<string>> versions;
    private readonly Dictionary<(string Id, string Version), ArtifactEntry> artifacts;

    internal Catalog(CatalogDocument document)
    {
        Artifacts = document.Artifacts;
        Sources = document.Sources;
        DefaultSource = document.DefaultSource;
        artifacts = Artifacts.ToDictionary(entry => (entry.Artifact, entry.Version));
        versions = Artifacts.GroupBy(entry => entry.Artifact, StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => (IReadOnlyList<string>)Array.AsReadOnly(group.Select(entry => entry.Version).ToArray()),
                StringComparer.Ordinal);
    }

    public string FormatVersion => CatalogDocument.SchemaVersion;

    public IReadOnlyList<ArtifactEntry> Artifacts { get; }

    /// <summary>Gets all declared archive sources, including sources unavailable to individual entries.</summary>
    /// <value>A read-only mapping from case-sensitive source names to their kinds.</value>
    public IReadOnlyDictionary<string, ArtifactSourceKind> Sources { get; }

    /// <summary>Gets the default source declared by the publisher.</summary>
    /// <value>The declared name or null when omitted, even when only one source is available.</value>
    public string? DefaultSource { get; }

    /// <summary>Reads and validates a catalog from the specified source.</summary>
    public static Task<Catalog> OpenAsync(CatalogSource source, CancellationToken cancellationToken = default)
        => new CatalogReader().ReadAsync(source, cancellationToken);

    /// <summary>Opens a catalog from the current stream position and leaves the stream open.</summary>
    public static Task<Catalog> OpenAsync(Stream stream, string? expectedSha256 = null,
        string? baseDirectory = null, CancellationToken cancellationToken = default)
        => new CatalogReader().ReadAsync(stream, expectedSha256, baseDirectory, cancellationToken);

    /// <summary>Opens catalog bytes using the supplied base directory for relative file sources.</summary>
    public static Task<Catalog> OpenAsync(ReadOnlyMemory<byte> bytes, string? expectedSha256 = null,
        string? baseDirectory = null, CancellationToken cancellationToken = default)
        => new CatalogReader().ReadAsync(bytes, expectedSha256, baseDirectory, cancellationToken);

    /// <summary>Selects an exact version or the newest compatible stable version for installation.</summary>
    public ArtifactInstallRequest Artifact(string id, string? version = null, ArtifactHostContext? hostContext = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return new(this, id, version, hostContext);
    }

    /// <summary>Mirrors every artifact version in this catalog.</summary>
    public ArtifactMirrorRequest Mirror()
        => Mirror(Artifacts.Select(entry => new MirrorSelection(entry.Artifact, entry.Version)));

    /// <summary>Mirrors every version of the specified artifact.</summary>
    public ArtifactMirrorRequest Mirror(string id)
        => Mirror(GetVersions(id).Select(version => new MirrorSelection(id, version)));

    /// <summary>Mirrors one exact artifact version.</summary>
    public ArtifactMirrorRequest Mirror(string id, string version)
        => Mirror([new MirrorSelection(id, version)]);

    /// <summary>Mirrors the specified artifact and version pairs.</summary>
    public ArtifactMirrorRequest Mirror(IEnumerable<MirrorSelection> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return new(this, entries.ToArray());
    }

    public bool TryGetVersions(string id, [NotNullWhen(true)] out IReadOnlyList<string>? versions)
    {
        ArgumentNullException.ThrowIfNull(id);
        return this.versions.TryGetValue(id, out versions);
    }

    public IReadOnlyList<string> GetVersions(string id)
        => TryGetVersions(id, out var result) ? result : throw new KeyNotFoundException($"Artifact '{id}' was not found.");

    public bool TryGetArtifact(string id, string version, [NotNullWhen(true)] out ArtifactEntry? artifact)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(version);
        return artifacts.TryGetValue((id, version), out artifact);
    }

    public ArtifactEntry GetArtifact(string id, string version)
        => TryGetArtifact(id, version, out var artifact)
            ? artifact : throw new KeyNotFoundException($"Artifact '{id}' version '{version}' was not found.");

    internal ArtifactEntry ResolveExact(string id, string version, ArtifactHostContext? hostContext,
        ArtifactVersionConstraints constraints = default, string? installedVersion = null)
    {
        constraints.CheckExact(version, installedVersion);
        var entry = GetArtifact(id, version);
        var compatibility = ArtifactCompatibility.Evaluate(entry, hostContext);
        if (!compatibility.IsCompatible)
            throw new ArtifactCompatibilityException(compatibility);

        return entry;
    }

    internal static Version? ParseArtifactVersion(string value, out bool prerelease)
    {
        var suffix = value.IndexOf('+');
        if (suffix >= 0)
            value = value[..suffix];
        var separator = value.IndexOf('-');
        prerelease = separator >= 0;
        var numbers = prerelease ? value[..separator] : value;
        return Version.TryParse(numbers, out var version)
            ? new Version(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0))
            : null;
    }

    internal ArtifactEntry? FindLatestStable(
        string id,
        IReadOnlyList<string> candidates,
        ArtifactHostContext? hostContext,
        CancellationToken cancellationToken,
        Func<Version, bool>? includeVersion = null,
        List<ArtifactCompatibilityResult>? rejected = null)
    {
        Version? latest = null;
        ArtifactEntry? target = null;
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parsed = ParseArtifactVersion(candidate, out var prerelease);
            if (parsed is null || prerelease || includeVersion?.Invoke(parsed) == false)
                continue;

            var entry = GetArtifact(id, candidate);
            var compatibility = ArtifactCompatibility.Evaluate(entry, hostContext);
            if (!compatibility.IsCompatible)
            {
                rejected?.Add(compatibility);
                continue;
            }

            if (latest is null || parsed > latest || (parsed == latest && string.CompareOrdinal(candidate, target!.Version) < 0))
            {
                latest = parsed;
                target = entry;
            }
        }

        return target;
    }
}
