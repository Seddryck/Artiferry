using System.Diagnostics;

namespace Artiferry.Core;

internal sealed class StagedDirectory : IDisposable
{
    private readonly string destination;
    private bool promoted;

    internal StagedDirectory(string destination)
    {
        this.destination = destination;
        var parent = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("The destination must have a parent directory.", nameof(destination));
        Directory.CreateDirectory(parent);
        StagingPath = Path.Combine(parent, "artiferry-stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(StagingPath);
    }

    internal string StagingPath { get; }

    public void Dispose()
    {
        if (!promoted)
            TryDelete(StagingPath);
    }

    internal void Promote(bool replaceExisting, Action<string, string>? move = null)
    {
        move ??= Directory.Move;
        if (!replaceExisting || !Directory.Exists(destination))
        {
            move(StagingPath, destination);
            promoted = true;
            return;
        }

        if ((File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The existing destination is a link or reparse point.");

        var backup = Path.Combine(Path.GetDirectoryName(destination)!, "artiferry-backup-" + Guid.NewGuid().ToString("N"));
        move(destination, backup);
        try
        {
            move(StagingPath, destination);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            try
            {
                move(backup, destination);
            }
            catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"Installation promotion and restoration failed. The backup remains at '{backup}'.",
                    new AggregateException(exception, rollback));
            }

            throw;
        }

        promoted = true;
        TryDelete(backup);
    }

    private static void TryDelete(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Artiferry could not remove temporary directory '{0}': {1}", path, exception.Message);
        }
    }
}
