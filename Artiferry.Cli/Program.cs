using System.Runtime.InteropServices;
using Artiferry.Core;

namespace Artiferry.Cli;

internal static class Program
{
    private const string Usage = "Usage: artiferry apply --lock <snapshot> --catalog <catalog.json> --inventory <inventory.json>";

    public static async Task<int> Main(string[] args)
    {
        if (args is ["--help"] or ["apply", "--help"])
        {
            Console.WriteLine(Usage);
            return 0;
        }

        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        if (args is ["apply", ..] && args.Length == 7)
        {
            for (var index = 1; index < args.Length; index += 2)
            {
                if (!string.IsNullOrWhiteSpace(args[index + 1]) && !args[index + 1].StartsWith("--", StringComparison.Ordinal))
                    options.TryAdd(args[index], args[index + 1]);
            }
        }

        if (!options.TryGetValue("--lock", out var snapshot) || !options.TryGetValue("--catalog", out var catalogPath)
            || !options.TryGetValue("--inventory", out var inventoryPath))
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += Cancel;
        try
        {
            var catalog = await Catalog.OpenAsync(CatalogSource.FromFile(catalogPath), cancellation.Token);
            var runtime = Environment.Version;
            var host = new ArtifactHostContext($"net{runtime.Major}.{runtime.Minor}", RuntimeInformation.RuntimeIdentifier,
                AppDomain.CurrentDomain.GetAssemblies().Where(assembly => !assembly.IsDynamic).Select(assembly => assembly.GetName()));
            var inventory = new Inventory(inventoryPath);
            var changes = await inventory.ApplyLockAsync(snapshot, catalog, host, cancellation.Token);
            Console.WriteLine($"Changed installations or receipts: {changes}");
            return 0;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Console.Error.WriteLine("Apply cancelled.");
            return 130;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Apply failed: {exception.Message}");
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= Cancel;
        }

        void Cancel(object? sender, ConsoleCancelEventArgs eventArgs)
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        }
    }
}
