using System.Reflection;

namespace Artiferry.Core.Testing;

public class AssemblyNameTest
{
    [Test]
    public void CoreAssembly_IsNamedArtiferry()
    {
        var assemblyPath = Path.Combine(TestContext.CurrentContext.TestDirectory, "Artiferry.dll");

        Assert.That(AssemblyName.GetAssemblyName(assemblyPath).Name, Is.EqualTo("Artiferry"));
    }
}
