using System.Reflection;
using System.Text.Json.Nodes;

namespace Artiferry.Core.Testing;

public class ArtifactCompatibilityTest
{
    private const string Requirements = """
        [
          {"type":"dotnet-assembly","name":"DubUrl.Core","version":"[2.0.0,3.0.0)"},
          {"type":"dotnet-tfm","anyOf":["net8.0","net10.0"]},
          {"type":"dotnet-rid","anyOf":["win-x64","linux-x64"]}
        ]
        """;

    [TestCase("2.0.0.0", true)]
    [TestCase("2.0.0", true)]
    [TestCase("2.9.9.1", true)]
    [TestCase("3.0.0.0", false)]
    [TestCase("1.9.9.9", false)]
    public async Task Evaluate_AssemblyRangesIncludeLowerAndExcludeUpperBound(string assemblyVersion, bool compatible)
    {
        using var root = new TestDirectory();
        var catalog = await ReadCatalogAsync(root.Path, ("1.0", Requirements));
        var entry = catalog.GetArtifact("sales-schema", "1.0");
        var host = new ArtifactHostContext("net8.0", "linux-x64", [new AssemblyName("duburl.core") { Version = Version.Parse(assemblyVersion) }]);

        var result = ArtifactCompatibility.Evaluate(entry, host);

        Assert.That(catalog.FormatVersion, Is.EqualTo("1.0"));
        Assert.That(entry.Requirements, Has.Count.EqualTo(3));
        Assert.That(result.IsCompatible, Is.EqualTo(compatible));
        if (!compatible)
            Assert.That(result.Diagnostics.Single().Code, Is.EqualTo(ArtifactCompatibilityDiagnosticCode.AssemblyVersionOutOfRange));
    }

    [Test]
    public async Task Evaluate_ReportsAllFailedRequirementsAndUsesExactTfmAndRid()
    {
        using var root = new TestDirectory();
        var catalog = await ReadCatalogAsync(root.Path, ("1.0", Requirements), ("1.1", null), ("1.2", "[]"));
        var host = new ArtifactHostContext("net9.0", "linux-arm64", []);

        var result = ArtifactCompatibility.Evaluate(catalog.GetArtifact("sales-schema", "1.0"), host);

        Assert.That(result.IsCompatible, Is.False);
        Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[]
        {
            ArtifactCompatibilityDiagnosticCode.AssemblyMissing,
            ArtifactCompatibilityDiagnosticCode.TargetFrameworkMismatch,
            ArtifactCompatibilityDiagnosticCode.RuntimeIdentifierMismatch,
        }));
        Assert.That(ArtifactCompatibility.Evaluate(catalog.GetArtifact("sales-schema", "1.1"), null).IsCompatible, Is.True);
        Assert.That(ArtifactCompatibility.Evaluate(catalog.GetArtifact("sales-schema", "1.2"), null).IsCompatible, Is.True);
    }

    [Test]
    public async Task Plan_LatestSkipsIncompatible_AndExplicitVersionReportsReasons()
    {
        using var root = new TestDirectory();
        var catalog = await ReadCatalogAsync(root.Path, ("1.1", null), ("1.2", Requirements),
            ("1.3", """[{"type":"dotnet-tfm","anyOf":["net10.0"]}]"""), ("2.0-rc.1", null));
        var current = await RecordCurrentAsync(root.Path);
        var host = new ArtifactHostContext("net8.0", "win-x64", [new AssemblyName("DubUrl.Core, Version=2.0.0.0")]);
        var updater = new ArtifactUpdater(catalog, current.Inventory, host, _ => throw new AssertionException("Planning accessed a fetcher."));

        var plan = await updater.PlanAsync(current.Directory);
        var error = Assert.ThrowsAsync<ArtifactCompatibilityException>(async () => await updater.PlanAsync(current.Directory, "1.3"));
        var exact = await updater.PlanAsync(current.Directory, "2.0-rc.1");

        Assert.That(plan.Target?.Version, Is.EqualTo("1.2"));
        Assert.That(plan.RejectedCandidates.Single().Artifact.Version, Is.EqualTo("1.3"));
        Assert.That(error!.Compatibility.Diagnostics.Single().Code, Is.EqualTo(ArtifactCompatibilityDiagnosticCode.TargetFrameworkMismatch));
        Assert.That(exact.Target?.Version, Is.EqualTo("2.0-rc.1"));
    }

    [Test]
    public async Task FluentUpdate_UsesNewestCompatibleStableVersionAndReturnsCurrentWhenUpToDate()
    {
        using var root = new TestDirectory();
        var catalog = await ReadCatalogAsync(root.Path, ("1.1", null), ("1.2", Requirements),
            ("1.3", """[{"type":"dotnet-tfm","anyOf":["net10.0"]}]"""), ("2.0-rc.1", null));
        var current = await RecordCurrentAsync(root.Path);
        var host = new ArtifactHostContext("net8.0", "win-x64", [new AssemblyName("DubUrl.Core, Version=2.0.0.0")]);
        var artifact = current.Inventory.Artifact("sales-schema");

        var plan = await artifact.PlanAsync(catalog, hostContext: host);
        var updated = await artifact.UpdateAsync(catalog, hostContext: host);
        var upToDate = await artifact.UpdateAsync(catalog, hostContext: host);
        var noUpdate = await artifact.PlanAsync(catalog, hostContext: host);

        Assert.That(plan.RejectedCandidates.Single().Artifact.Version, Is.EqualTo("1.3"));
        Assert.That(plan.Target?.Version, Is.EqualTo(updated.Version));
        Assert.That(noUpdate.HasUpdate, Is.False);
        Assert.That(updated.Version, Is.EqualTo("1.2"));
        Assert.That(updated.Source, Is.EqualTo("offline"));
        Assert.That(updated.Directory, Is.EqualTo(current.Directory));
        Assert.That(upToDate, Is.EqualTo(updated));
        Assert.That(await current.Inventory.FindAsync(current.Directory), Is.EqualTo(updated));
    }

    [Test]
    public async Task Plan_OnlyIncompatibleCandidatesOrMissingContext_ProvidesNoTargetAndReasons()
    {
        using var root = new TestDirectory();
        var catalog = await ReadCatalogAsync(root.Path, ("1.1", Requirements));
        var current = await RecordCurrentAsync(root.Path);
        var updater = new ArtifactUpdater(catalog, current.Inventory);
        var incompatible = new ArtifactUpdater(catalog, current.Inventory, new ArtifactHostContext("net9.0", "linux-x64", []));

        var plan = await updater.PlanAsync(current.Directory, string.Empty);
        var incompatiblePlan = await incompatible.PlanAsync(current.Directory);
        var error = Assert.ThrowsAsync<ArtifactCompatibilityException>(async () => await updater.PlanAsync(current.Directory, "1.1"));

        var request = current.Inventory.Artifact("sales-schema");
        var fluent = Assert.ThrowsAsync<ArtifactCompatibilityException>(() => request.PlanAsync(catalog, "1.1"));
        var update = Assert.ThrowsAsync<ArtifactCompatibilityException>(() => request.UpdateAsync(catalog, "1.1"));
        var install = Assert.ThrowsAsync<ArtifactCompatibilityException>(() => catalog.Artifact("sales-schema", "1.1").ValidateAsync());
        foreach (var failure in new[] { fluent, update, install })
            Assert.That(failure!.Compatibility.Diagnostics, Is.EqualTo(error!.Compatibility.Diagnostics));

        Assert.That(incompatiblePlan.HasUpdate, Is.False);
        Assert.That(incompatiblePlan.RejectedCandidates.Single().Diagnostics, Has.Count.EqualTo(2));
        Assert.That(plan.HasUpdate, Is.False);
        Assert.That(plan.RejectedCandidates.Single().Diagnostics.Select(diagnostic => diagnostic.Code),
            Is.All.EqualTo(ArtifactCompatibilityDiagnosticCode.HostContextRequired));
        Assert.That(error!.Compatibility.Diagnostics.Select(diagnostic => diagnostic.Code),
            Is.All.EqualTo(ArtifactCompatibilityDiagnosticCode.HostContextRequired));
    }

    [TestCase("{}")]
    [TestCase("""[{"type":"unknown"}]""")]
    [TestCase("""[{"type":"dotnet-rid","anyOf":[]}]""")]
    [TestCase("""[{"type":"dotnet-assembly","name":"DubUrl.Core","version":"bad"}]""")]
    public void Read_InvalidRequires_ReportsInvalidCatalog(string requirements)
    {
        using var root = new TestDirectory();

        var error = Assert.ThrowsAsync<CatalogReadException>(async () => await ReadCatalogAsync(root.Path, ("1.0", requirements)));

        Assert.That(error!.Inspection.DiagnosticCode, Is.EqualTo(CatalogDiagnosticCode.InvalidDocument));
    }

    [Test]
    public async Task Mirror_RetainsRequirementsAndTheirMeaning()
    {
        using var root = new TestDirectory();
        var catalog = await ReadCatalogAsync(root.Path, ("1.0", Requirements));
        var mirror = new ArtifactMirror(catalog, source => new ArtifactFetcher(source));
        var result = await mirror.CreateAsync(MirrorTarget.Offline(Path.Combine(root.Path, "mirror")), [new("sales-schema", "1.0")]);
        var exported = await new CatalogReader().ReadAsync(CatalogSource.FromFile(result.CatalogPath));

        var artifact = exported.GetArtifact("sales-schema", "1.0");
        Assert.That(artifact.Requirements, Has.Count.EqualTo(3));
        Assert.That(artifact.Requirements[0].VersionRange, Is.EqualTo("[2.0.0,3.0.0)"));
        Assert.That(ArtifactCompatibility.Evaluate(artifact, null).IsCompatible, Is.False);
    }

    private static async Task<(Inventory Inventory, string Directory)> RecordCurrentAsync(string root)
    {
        var destination = Path.Combine(root, "installed");
        var inventory = new Inventory(Path.Combine(root, "installed.json"));
        await inventory.RecordAsync(new("sales-schema", "1.0", "offline", destination));
        return (inventory, destination);
    }

    private static async Task<Catalog> ReadCatalogAsync(string root, params (string Version, string? Requirements)[] items)
    {
        var document = JsonNode.Parse(CatalogDocumentTest.ExampleBytes())!;
        document["sources"] = JsonNode.Parse("""{"offline":{"type":"file-zip","base":"./archives","template":"{id}-{version}.zip"}}""");
        document["defaultSource"] = "offline";

        var zip = ZipTestData.Create(("file.txt", "payload"));
        var archiveDirectory = Directory.CreateDirectory(Path.Combine(root, "archives")).FullName;
        var artifacts = new JsonArray();
        foreach (var (version, requirements) in items)
        {
            var artifact = new JsonObject
            {
                ["artifact"] = "sales-schema",
                ["version"] = version,
                ["digests"] = new JsonObject { ["archive"] = ArtifactFetcherTest.Digest(zip) },
            };
            if (requirements is not null)
                artifact["requires"] = JsonNode.Parse(requirements);

            artifacts.Add(artifact);
            await File.WriteAllBytesAsync(Path.Combine(archiveDirectory, $"sales-schema-{version}.zip"), zip);
        }

        document["artifacts"] = artifacts;
        var path = Path.Combine(root, "catalog.json");
        await File.WriteAllTextAsync(path, document.ToJsonString());
        return await new CatalogReader().ReadAsync(CatalogSource.FromFile(path));
    }
}
