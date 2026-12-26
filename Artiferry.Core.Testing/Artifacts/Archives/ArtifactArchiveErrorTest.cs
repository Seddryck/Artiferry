using System.Buffers.Binary;

namespace Artiferry.Core.Testing;

public class ArtifactArchiveErrorTest
{
    [Test]
    public async Task DigestMismatchIsReportedByFetchValidateAndInstall()
    {
        using var root = new TestDirectory();
        var path = Path.Combine(root.Path, "archive.zip");
        var fetcher = await ZipTestData.CreateFetcherAsync(path, ZipTestData.Create(("a.txt", "expected")));
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        var destination = Path.Combine(root.Path, "installed");
        var installer = new ArtifactInstaller(fetcher);

        var fetchError = Assert.ThrowsAsync<ArtifactArchiveException>(async () => await fetcher.FetchAsync());
        var validateError = Assert.ThrowsAsync<ArtifactArchiveException>(async () => await installer.ValidateAsync());
        var installError = Assert.ThrowsAsync<ArtifactArchiveException>(async () => await installer.InstallAsync(destination));

        Assert.That(new[] { fetchError!.Code, validateError!.Code, installError!.Code },
            Is.All.EqualTo(ArtifactArchiveError.DigestMismatch));
    }

    [TestCase("invalid", ArtifactArchiveError.InvalidZip)]
    [TestCase("unsafe", ArtifactArchiveError.UnsafeEntry)]
    [TestCase("conflict", ArtifactArchiveError.ConflictingEntries)]
    public async Task ValidateAndInstallDistinguishZipStructureAndEntryErrors(string scenario, ArtifactArchiveError expected)
    {
        using var root = new TestDirectory();
        var zip = scenario switch
        {
            "invalid" => new byte[] { 1, 2, 3 },
            "unsafe" => ZipTestData.Create(("../escape.txt", "outside")),
            _ => ZipTestData.Create(("bin/a.txt", "file"), ("bin", "conflict")),
        };
        var fetcher = await ZipTestData.CreateFetcherAsync(Path.Combine(root.Path, "archive.zip"), zip);
        var installer = new ArtifactInstaller(fetcher);
        var validateError = Assert.ThrowsAsync<ArtifactArchiveException>(async () => await installer.ValidateAsync());
        var installError = Assert.ThrowsAsync<ArtifactArchiveException>(
            async () => await installer.InstallAsync(Path.Combine(root.Path, "installed")));

        Assert.That(validateError!.Code, Is.EqualTo(expected));
        Assert.That(installError!.Code, Is.EqualTo(expected));
    }

    [Test]
    public async Task ReadingAnUnsupportedZipEntryInsideAValidatorReportsInvalidZip()
    {
        using var root = new TestDirectory();
        var archive = ZipTestData.Create(("file.txt", "payload"));
        for (var index = 0; index <= archive.Length - 12; index++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(archive.AsSpan(index)) == 0x02014b50)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(archive.AsSpan(index + 10), 99);
                break;
            }
        }

        var fetcher = await ZipTestData.CreateFetcherAsync(Path.Combine(root.Path, "archive.zip"), archive);
        var installer = new ArtifactInstaller(fetcher).AddValidation((files, _) =>
        {
            using var stream = files.Single().OpenRead();
            stream.ReadByte();
            return ValueTask.FromResult<IReadOnlyList<ArtifactViolation>>([]);
        });
        var error = Assert.ThrowsAsync<ArtifactArchiveException>(async () => await installer.ValidateAsync());

        Assert.That(error!.Code, Is.EqualTo(ArtifactArchiveError.InvalidZip));
        Assert.That(error.FileName, Is.EqualTo("file.txt"));
    }
}
