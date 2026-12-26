namespace Artiferry.Core;

internal static class ValidationRunner
{
    internal static async Task RunAsync<T>(T[] callbacks, Func<T, ValueTask<IReadOnlyList<ArtifactViolation>>> invoke,
        string label, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (callbacks.Length == 0)
            return;

        var violations = new List<ArtifactViolation>();
        for (var index = 0; index < callbacks.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var findings = await invoke(callbacks[index]).ConfigureAwait(false);
                violations.AddRange(findings);
            }
            catch (Exception exception)
            {
                // A callback can have its own timeout. Only caller cancellation stops the operation.
                token.ThrowIfCancellationRequested();
                if (exception is ArtifactArchiveException { Code: ArtifactArchiveError.InvalidZip })
                    throw;

                violations.Add(new("validation-error", $"{label} {index + 1} failed: {exception.Message}"));
            }
        }

        token.ThrowIfCancellationRequested();
        if (violations.Count > 0)
            throw new ArtifactValidationException(violations);
    }
}
