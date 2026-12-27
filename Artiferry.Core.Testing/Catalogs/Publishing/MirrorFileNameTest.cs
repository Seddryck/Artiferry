namespace Artiferry.Core.Testing;

public class MirrorFileNameTest
{
    private static IEnumerable<string> InvalidNames()
    {
        yield return "cOn";
        yield return "PRN.json";
        yield return "Aux.backup.json";
        yield return "NUL.json";
        yield return "Lpt9.backup.json";
        for (var index = 1; index <= 9; index++)
        {
            yield return $"COM{index}.json";
            yield return $"lpt{index}";
        }

        yield return "conIN$";
        yield return "COM¹.json";
        yield return "NUL .json";
        yield return "archives";
        yield return "ARCHIVES";
        yield return "catalog.";
        yield return "catalog.json ";
        yield return "bad|name.json";
        yield return ".";
        yield return "..";
        yield return "";
    }

    [Test]
    public async Task InvalidName_FailsBeforeStagingOrFetching([Values] bool hosted, [ValueSource(nameof(InvalidNames))] string name)
        => await AssertRejectedAsync(hosted, hosted ? Uri.EscapeDataString(name) : name);

    [TestCase("%4EUL.json")]
    [TestCase("folder%2Fcatalog.json")]
    [TestCase("folder%5Ccatalog.json")]
    [TestCase("catalog%3F.json")]
    public async Task EncodedHttpsName_ValidatesDecodedSegment(string segment)
        => await AssertRejectedAsync(true, segment);

    [Test]
    public async Task ValidName_CreatesReadableCatalog([Values] bool hosted,
        [Values("console.json", "auxiliary.json", "COM10.json", "catalog.json", "connectors.json")] string name)
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", ZipTestData.Create(("data.txt", "payload"))));
        var output = Path.Combine(root.Path, "mirror");
        var result = await Request(catalog, output, hosted, name).CreateAsync();

        Assert.That(result.CatalogPath, Is.EqualTo(Path.Combine(output, name)));
        var copied = await Catalog.OpenAsync(CatalogSource.FromFile(result.CatalogPath));
        var entry = copied.GetArtifact("sales-schema", "1.0");
        Assert.That(entry.GetSource().Kind, Is.EqualTo(hosted ? ArtifactSourceKind.HttpsZip : ArtifactSourceKind.FileZip));
        Assert.That(entry.ArchiveDigest, Is.EqualTo(catalog.Artifacts.Single().ArchiveDigest));
    }

    private static async Task AssertRejectedAsync(bool hosted, string name)
    {
        using var root = new TestDirectory();
        var catalog = await OfflineTestCatalog.CreateAsync(root.Path, ("1.0", ZipTestData.Create(("data.txt", "payload"))));
        var parent = Path.Combine(root.Path, "unpublished");
        var output = Path.Combine(parent, "mirror");
        var request = Request(catalog, output, hosted, name)
            .WithFetcherFactory(_ => throw new AssertionException("An invalid filename reached the fetcher factory."));

        Assert.ThrowsAsync<ArgumentException>(() => request.CreateAsync());
        // Staging creates the parent even when a failed operation removes the staging directory.
        Assert.That(Directory.Exists(parent), Is.False);
    }

    private static ArtifactMirrorRequest Request(Catalog catalog, string output, bool hosted, string name)
    {
        var location = hosted
            ? CatalogSource.FromHttps(new Uri("https://mirror.example/releases/" + name))
            : CatalogSource.FromFile(output + Path.DirectorySeparatorChar + name);
        return catalog.Mirror().WithCatalogLocation(location).WriteTo(output);
    }
}
