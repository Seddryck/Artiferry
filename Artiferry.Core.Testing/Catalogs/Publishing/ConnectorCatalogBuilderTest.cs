using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Artiferry.Core.Testing;

public class ConnectorCatalogBuilderTest
{
    [Test]
    public async Task BuildSigned_ReservesAndReturnsTheSignatureWrittenToTheSnapshot()
    {
        using var root = new TestDirectory();
        using var key = RSA.Create(2048);
        await File.WriteAllBytesAsync(Path.Combine(root.Path, "pack.zip"), CreatePack());
        var publisher = new CatalogPublisher("Stable", key, Path.Combine(root.Path, "state"));
        var expiry = DateTimeOffset.UtcNow.AddDays(1);
        var result = await new ConnectorCatalogBuilder().BuildSignedAsync(root.Path, Path.Combine(root.Path, "snapshot"), publisher, expiry);
        var publication = result.Publication!;
        var signature = await File.ReadAllBytesAsync(result.SignaturePath);
        var catalog = await File.ReadAllBytesAsync(result.CatalogPath);
        var keys = new Dictionary<string, RSA> { [publication.KeyId] = key };
        var verified = CatalogSignature.Verify(catalog, signature, keys, "stable");

        Assert.That(publication.Signature, Is.EqualTo(signature));
        Assert.That(verified.Claims!.Revision, Is.EqualTo(publication.Revision));
        Assert.That(verified.Claims.ExpiresAt, Is.EqualTo(expiry));
        Assert.That((await publisher.SignAsync(catalog)).Revision, Is.EqualTo(2));
    }

    [Test]
    public async Task Build_PublishesRelocatableSignedSnapshotWithExactArchives()
    {
        using var root = new TestDirectory();
        var input = Directory.CreateDirectory(Path.Combine(root.Path, "input")).FullName;
        var output = Path.Combine(root.Path, "snapshot");
        var first = CreatePack(version: "1.0.0", scenario: "portable");
        var second = CreatePack(version: "2.0.0");
        await File.WriteAllBytesAsync(Path.Combine(input, "unrelated-name.ZIP"), second);
        await File.WriteAllBytesAsync(Path.Combine(input, "another.zip"), first);
        await File.WriteAllTextAsync(Path.Combine(input, "ignored.txt"), "not an archive");
        using var key = RSA.Create(2048);

        var result = await new ConnectorCatalogBuilder().BuildAsync(input, output, key, "publisher-2026");

        Assert.That(result.ArtifactCount, Is.EqualTo(2));
        Assert.That(result.CatalogPath, Is.EqualTo(Path.Combine(output, "catalog.json")));
        Assert.That(result.SignaturePath, Is.EqualTo(Path.Combine(output, "catalog.json.sig")));
        var relocated = Path.Combine(root.Path, "relocated");
        Directory.Move(output, relocated);
        var catalogPath = Path.Combine(relocated, Path.GetFileName(result.CatalogPath));
        var bytes = await File.ReadAllBytesAsync(catalogPath);
        var signature = await File.ReadAllBytesAsync(Path.Combine(relocated, Path.GetFileName(result.SignaturePath)));
        using var publicKey = RSA.Create();
        publicKey.ImportParameters(key.ExportParameters(false));
        Assert.That(CatalogSignature.Verify(bytes, signature, new Dictionary<string, RSA> { ["publisher-2026"] = publicKey }).Status,
            Is.EqualTo(CatalogSignatureStatus.Valid));

        var catalog = await new CatalogReader().ReadAsync(bytes, baseDirectory: relocated);
        Assert.That(catalog.GetVersions("fixture"), Is.EqualTo(new[] { "1.0.0", "2.0.0" }));
        Assert.That(catalog.GetArtifact("fixture", "1.0.0").Requirements.Select(requirement => requirement.Kind),
            Is.EqualTo(new[] { ArtifactRequirementKind.DotNetTargetFramework }));
        var entry = catalog.GetArtifact("fixture", "2.0.0");
        var metadata = entry.Metadata!.Value;
        Assert.That(metadata.GetProperty("provider").GetString(), Is.EqualTo("fixture"));
        Assert.That(metadata.GetProperty("databases")[0].GetProperty("schemes")[0].GetString(), Is.EqualTo("fixture-db"));
        Assert.That(metadata.GetProperty("extension").GetProperty("revision").GetInt32(), Is.EqualTo(7));
        Assert.That(metadata.TryGetProperty("downloadUri", out _), Is.False);
        Assert.That(metadata.TryGetProperty("sha256", out _), Is.False);
        Assert.That(metadata.TryGetProperty("catalogProvenance", out _), Is.False);
        Assert.That(entry.Requirements.Select(requirement => requirement.Kind), Is.EqualTo(new[]
        {
            ArtifactRequirementKind.DotNetAssembly, ArtifactRequirementKind.DotNetTargetFramework, ArtifactRequirementKind.DotNetRuntimeIdentifier,
        }));
        Assert.That(entry.Requirements[0].Name, Is.EqualTo("DubUrl.Core"));
        Assert.That(entry.Requirements[0].VersionRange, Is.EqualTo("[2.0.0]"));
        Assert.That(entry.Requirements[1].AnyOf, Is.EqualTo(new[] { "net8.0", "net10.0" }));
        Assert.That(entry.Requirements[2].AnyOf, Is.EqualTo(new[] { "win-x64" }));

        foreach (var (version, archive) in new[] { ("1.0.0", first), ("2.0.0", second) })
        {
            var artifact = catalog.GetArtifact("fixture", version);
            Assert.That(artifact.ArchiveDigest, Is.EqualTo(ArtifactTestData.Digest(archive)));
            Assert.That(File.Exists(Path.Combine(relocated, "archives", "fixture", version + ".zip")), Is.True);
            await using var fetched = await new ArtifactFetcher(artifact.GetSource()).FetchAsync();
            using var copy = new MemoryStream();
            await fetched.CopyToAsync(copy);
            Assert.That(copy.ToArray(), Is.EqualTo(archive));
        }
    }

    [Test]
    public async Task Publishers_ShareEntryFormatAndKeepTheirOwnOrderingAndSources()
    {
        using var root = new TestDirectory();
        using var key = RSA.Create(2048);
        var input = Directory.CreateDirectory(Path.Combine(root.Path, "input")).FullName;
        var packs = new[] { CreatePack("zeta"), CreatePack("alpha", "2.0.0"), CreatePack("alpha") };
        var builder = new ConnectorCatalogBuilder();
        async Task<ConnectorCatalogBuildResult> BuildAsync(string name, IEnumerable<byte[]> archives)
        {
            var index = 0;
            foreach (var archive in archives)
                await File.WriteAllBytesAsync(Path.Combine(input, $"{index++}.zip"), archive);

            return await builder.BuildAsync(input, Path.Combine(root.Path, name), key, "publisher");
        }

        var snapshot = await BuildAsync("first", packs);
        var repeated = await BuildAsync("second", packs.AsEnumerable().Reverse());
        var bytes = await File.ReadAllBytesAsync(snapshot.CatalogPath);
        Assert.That(await File.ReadAllBytesAsync(repeated.CatalogPath), Is.EqualTo(bytes));
        var catalog = await Catalog.OpenAsync(CatalogSource.FromFile(snapshot.CatalogPath));
        Assert.That(catalog.Artifacts.Select(e => e.Artifact + "/" + e.Version),
            Is.EqualTo(new[] { "alpha/1.0.0", "alpha/2.0.0", "zeta/1.0.0" }));

        var mirror = await catalog.Mirror(catalog.Artifacts.Reverse().Select(e => new MirrorSelection(e.Artifact, e.Version)))
            .WriteTo(Path.Combine(root.Path, "mirror")).CreateAsync();
        var original = JsonNode.Parse(bytes)!;
        var copy = JsonNode.Parse(await File.ReadAllBytesAsync(mirror.CatalogPath))!;
        Assert.That(original["defaultSource"]!.GetValue<string>(), Is.EqualTo("archives"));
        Assert.That(copy["defaultSource"]!.GetValue<string>(), Is.EqualTo("mirror"));
        Assert.That(JsonNode.DeepEquals(original["sources"]!["archives"], copy["sources"]!["mirror"]), Is.True);
        Assert.That(original["sources"]!["archives"]!["base"]!.GetValue<string>(), Is.EqualTo("./archives"));
        Assert.That(original["sources"]!["archives"]!["template"]!.GetValue<string>(), Is.EqualTo("{id}/{version}.zip"));

        var mirrored = await Catalog.OpenAsync(CatalogSource.FromFile(mirror.CatalogPath));
        Assert.That(mirrored.FormatVersion, Is.EqualTo("1.0"));
        Assert.That(mirrored.Artifacts.Count, Is.EqualTo(packs.Length));
        for (var index = 0; index < packs.Length; index++)
        {
            Assert.That(JsonNode.DeepEquals(copy["artifacts"]![index], original["artifacts"]![packs.Length - index - 1]), Is.True);
            var entry = mirrored.Artifacts[index];
            Assert.That(entry.ArchiveDigest, Is.EqualTo(ArtifactTestData.Digest(packs[index])));
            await using var fetched = await new ArtifactFetcher(entry.GetSource()).FetchAsync();
            Assert.That(fetched.Length, Is.EqualTo(packs[index].Length));
        }

        var signature = await File.ReadAllBytesAsync(snapshot.SignaturePath);
        var keys = new Dictionary<string, RSA> { ["publisher"] = key };
        Assert.That(CatalogSignature.Verify(bytes, signature, keys).Status, Is.EqualTo(CatalogSignatureStatus.Valid));
        bytes[0] ^= 1;
        Assert.That(CatalogSignature.Verify(bytes, signature, keys).Status, Is.EqualTo(CatalogSignatureStatus.InvalidSignature));
    }

    [Test]
    public async Task Build_SigningFailureCleansStaging()
    {
        using var root = new TestDirectory();
        using var key = RSA.Create(2048);
        await File.WriteAllBytesAsync(Path.Combine(root.Path, "pack.zip"), CreatePack());
        var output = Path.Combine(root.Path, "snapshot");
        Assert.ThrowsAsync<ArgumentException>(() => new ConnectorCatalogBuilder().BuildAsync(root.Path, output, key, ""));
        AssertUnpublished(root.Path, output);
    }

    [TestCase("invalid-json", "invalid JSON")]
    [TestCase("invalid-identity", "portable catalog artifact ID")]
    [TestCase("invalid-version", "portable package version")]
    [TestCase("invalid-database", "databases")]
    [TestCase("invalid-range", "dubUrlApiRange")]
    [TestCase("missing-manifest", "provider-pack.json")]
    [TestCase("missing-driver", "driver.dll")]
    [TestCase("missing-implementation", "other.dll")]
    [TestCase("conflict", "conflicts with")]
    public async Task Build_RejectsBadMetadataOrConflictingEntriesWithoutPublishing(string scenario, string message)
    {
        using var root = new TestDirectory();
        var input = Directory.CreateDirectory(Path.Combine(root.Path, "input")).FullName;
        var output = Path.Combine(root.Path, "snapshot");
        await File.WriteAllBytesAsync(Path.Combine(input, "a-valid.zip"), CreatePack(id: "first"));
        await File.WriteAllBytesAsync(Path.Combine(input, "b-invalid.zip"), CreatePack(id: "FIRST", scenario: scenario));
        using var key = RSA.Create(2048);

        var failure = Assert.ThrowsAsync<InvalidDataException>(
            async () => await new ConnectorCatalogBuilder().BuildAsync(input, output, key, "publisher"));

        Assert.That(failure!.Message, Does.Contain("b-invalid.zip").And.Contain(message));
        AssertUnpublished(root.Path, output);
    }

    [TestCase("not-zip", ArtifactArchiveError.InvalidZip)]
    [TestCase("bad-crc", ArtifactArchiveError.InvalidZip)]
    [TestCase("traversal", ArtifactArchiveError.UnsafeEntry)]
    [TestCase("reserved-path", ArtifactArchiveError.UnsafeEntry)]
    [TestCase("duplicate-path", ArtifactArchiveError.ConflictingEntries)]
    public async Task Build_RejectsUnreadableUnsafeOrConflictingArchivePaths(string scenario, ArtifactArchiveError code)
    {
        using var root = new TestDirectory();
        var input = Directory.CreateDirectory(Path.Combine(root.Path, "input")).FullName;
        var output = Path.Combine(root.Path, "snapshot");
        await File.WriteAllBytesAsync(Path.Combine(input, "unsafe.zip"), CreatePack(scenario: scenario));
        using var key = RSA.Create(2048);

        var failure = Assert.ThrowsAsync<ArtifactArchiveException>(
            async () => await new ConnectorCatalogBuilder().BuildAsync(input, output, key, "publisher"));

        Assert.That(failure!.Code, Is.EqualTo(code));
        Assert.That(failure.Message, Does.Contain("unsafe.zip"));
        AssertUnpublished(root.Path, output);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Build_PreservesAnExistingOutputPath(bool isDirectory)
    {
        using var root = new TestDirectory();
        var output = Path.Combine(root.Path, "existing");
        if (isDirectory)
            Directory.CreateDirectory(output);
        var sentinel = isDirectory ? Path.Combine(output, "sentinel.txt") : output;
        await File.WriteAllTextAsync(sentinel, "keep me");
        using var key = RSA.Create(2048);

        Assert.ThrowsAsync<IOException>(async () => await new ConnectorCatalogBuilder().BuildAsync(root.Path, output, key, "publisher"));

        Assert.That(await File.ReadAllTextAsync(sentinel), Is.EqualTo("keep me"));
        Assert.That(Directory.GetDirectories(root.Path, "artiferry-stage-*"), Is.Empty);
    }

    [Test]
    public void Build_ReportsMissingOrEmptyInputDirectory()
    {
        using var root = new TestDirectory();
        using var key = RSA.Create(2048);
        var builder = new ConnectorCatalogBuilder();
        var output = Path.Combine(root.Path, "snapshot");

        Assert.ThrowsAsync<DirectoryNotFoundException>(
            async () => await builder.BuildAsync(Path.Combine(root.Path, "missing"), output, key, "publisher"));
        Assert.ThrowsAsync<InvalidDataException>(async () => await builder.BuildAsync(root.Path, output, key, "publisher"));

        AssertUnpublished(root.Path, output);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Build_OnCancellationLeavesNoPartialSnapshot(bool cancelBeforeBuild)
    {
        using var root = new TestDirectory();
        var input = Directory.CreateDirectory(Path.Combine(root.Path, "input")).FullName;
        var output = Path.Combine(root.Path, "snapshot");
        await File.WriteAllBytesAsync(Path.Combine(input, "valid.zip"), CreatePack());
        using var cancellation = new CancellationTokenSource();
        using var privateKey = RSA.Create(2048);
        using var key = new CancellingSigningKey(privateKey, cancellation);
        if (cancelBeforeBuild)
            cancellation.Cancel();

        Assert.CatchAsync<OperationCanceledException>(
            async () => await new ConnectorCatalogBuilder().BuildAsync(input, output, key, "publisher", cancellation.Token));

        Assert.That(key.SignCalled, Is.EqualTo(!cancelBeforeBuild));
        AssertUnpublished(root.Path, output);
    }

    private static void AssertUnpublished(string root, string output)
    {
        Assert.That(Path.Exists(output), Is.False);
        Assert.That(Directory.GetDirectories(root, "artiferry-stage-*"), Is.Empty);
    }

    private static byte[] CreatePack(string id = "fixture", string version = "1.0.0", string? scenario = null)
    {
        if (scenario == "not-zip")
            return "not a ZIP"u8.ToArray();

        var manifest = new JsonObject
        {
            ["provider"] = scenario == "invalid-identity" ? "../escape" : id,
            ["version"] = scenario == "invalid-version" ? "invalid" : version,
            ["aliases"] = new JsonArray("alias"),
            ["assembly"] = "module.dll",
            ["driver"] = "driver",
            ["driverAssembly"] = null,
            ["implementationAssemblies"] = new JsonArray(scenario == "missing-implementation" ? "other.dll" : "module.dll"),
            ["dubUrlApiRange"] = scenario switch { "invalid-range" => "anything", "portable" => "*", _ => "2.0.0" },
            ["databases"] = scenario == "invalid-database" ? new JsonArray()
                : new JsonArray(new JsonObject { ["name"] = "Fixture", ["schemes"] = new JsonArray("fixture-db") }),
            ["targetFrameworks"] = new JsonArray("NET8.0", "net10.0"),
            ["runtimeIdentifiers"] = scenario == "portable" ? new JsonArray() : new JsonArray("WIN-X64"),
            ["catalogProvenance"] = new JsonObject(),
            ["downloadUri"] = "https://example.test/other.zip",
            ["sha256"] = new string('0', 64),
            ["extension"] = new JsonObject { ["revision"] = 7 },
        };

        var files = new List<(string, string)> { ("module.dll", "module fixture") };
        if (scenario != "missing-driver")
            files.Add(("driver.dll", "driver fixture"));
        if (scenario != "missing-manifest")
            files.Add(("provider-pack.json", scenario == "invalid-json" ? "{" : manifest.ToJsonString()));

        switch (scenario)
        {
            case "traversal":
                files.Add(("../escape.txt", "unsafe"));
                break;
            case "reserved-path":
                files.Add(("CON.txt", "unsafe"));
                break;
            case "duplicate-path":
                files.Add(("MODULE.dll", "duplicate"));
                break;
        }

        var bytes = ZipTestData.Create(files.ToArray());
        if (scenario == "bad-crc")
        {
            var centralDirectory = bytes.AsSpan().IndexOf("PK\u0001\u0002"u8);
            bytes[centralDirectory + 16] ^= 0xff;
        }

        return bytes;
    }

    private sealed class CancellingSigningKey(RSA key, CancellationTokenSource cancellation) : RSA
    {
        public bool SignCalled { get; private set; }

        public override int KeySize => key.KeySize;

        public override byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding)
        {
            SignCalled = true;
            cancellation.Cancel();
            return key.SignHash(hash, hashAlgorithm, padding);
        }

        public override RSAParameters ExportParameters(bool includePrivateParameters) => throw new NotSupportedException();

        public override void ImportParameters(RSAParameters parameters) => throw new NotSupportedException();
    }
}
