using System.Text.Json;

namespace Artiferry.Core;

/// <summary>Validates the complete, digest-verified OCI manifest before its archive blob is fetched.</summary>
/// <remarks>The manifest is read-only and can be used until the callback completes. Clone it to retain a copy.</remarks>
public delegate ValueTask<IReadOnlyList<ArtifactViolation>> OciManifestValidation(
    JsonElement manifest, CancellationToken cancellationToken);
