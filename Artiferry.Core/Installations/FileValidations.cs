namespace Artiferry.Core;

internal sealed class FileValidations
{
    private readonly List<ArtifactValidation> callbacks = [];

    internal void Add(ArtifactValidation validation)
    {
        ArgumentNullException.ThrowIfNull(validation);
        lock (callbacks)
            callbacks.Add(validation);
    }

    internal ArtifactValidation[] Capture()
    {
        lock (callbacks)
            return callbacks.ToArray();
    }
}
