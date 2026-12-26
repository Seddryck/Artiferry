using System.Text;
using System.Text.Json.Nodes;

namespace Artiferry.Core.Testing;

public class CatalogDocumentTest
{
    [Test]
    public void Parse_Example_ResolvesBothSources()
    {
        var artifact = CatalogDocument.Parse(ExampleBytes()).Artifacts.Single();

        Assert.That(artifact.Sources[0].Location, Is.EqualTo("https://releases.example/sales-schema-1.0.zip"));
        Assert.That(artifact.Sources[1].Location, Is.EqualTo("registry.example/artifacts/sales-schema"));
        Assert.That(artifact.Sources[1].ManifestDigest, Is.EqualTo("sha256:" + new string('b', 64)));
        Assert.That(artifact.Sources.Select(source => source.ArchiveDigest), Is.All.EqualTo("sha256:" + new string('a', 64)));
    }

    [Test]
    public void Parse_RejectsDuplicateIdentityAndInvalidDigest()
    {
        var document = JsonNode.Parse(ExampleBytes())!.AsObject();
        var artifacts = document["artifacts"]!.AsArray();
        artifacts.Add(artifacts[0]!.DeepClone());
        Assert.Throws<InvalidDataException>(() => CatalogDocument.Parse(Encoding.UTF8.GetBytes(document.ToJsonString())));

        artifacts.RemoveAt(1);
        artifacts[0]!["digests"]!["archive"] = "sha256:no";
        Assert.Throws<InvalidDataException>(() => CatalogDocument.Parse(Encoding.UTF8.GetBytes(document.ToJsonString())));
    }

    [Test]
    public void Parse_ArtifactWithoutManifest_UsesZipSources()
    {
        var document = JsonNode.Parse(ExampleBytes())!.AsObject();
        document["artifacts"]![0]!["digests"]!.AsObject().Remove("manifest");

        var artifact = CatalogDocument.Parse(Encoding.UTF8.GetBytes(document.ToJsonString())).Artifacts.Single();

        Assert.That(artifact.Sources.Select(source => source.Kind), Is.EqualTo(new[] { ArtifactSourceKind.HttpsZip }));
    }

    internal static byte[] ExampleBytes()
    {
        using var resource = typeof(CatalogDocumentTest).Assembly.GetManifestResourceStream("catalog-1.0.json")!;
        using var bytes = new MemoryStream();
        resource.CopyTo(bytes);
        return bytes.ToArray();
    }
}
