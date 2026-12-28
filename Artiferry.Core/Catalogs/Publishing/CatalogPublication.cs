namespace Artiferry.Core;

/// <summary>The detached v2 signature and reserved identity of a published snapshot.</summary>
public sealed record CatalogPublication(byte[] Signature, string SourceId, string KeyId, long Revision, DateTimeOffset? ExpiresAt);
