using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SteelplayBridge.Ds4Windows;
using SteelplayBridge.Profiles;

namespace SteelplayBridge.Tests;

[TestClass]
public sealed class PublicProfileTests
{
    private readonly string root = Directory.CreateTempSubdirectory("studio-test-").FullName;

    [TestCleanup]
    public void Clean() => Directory.Delete(root, true);

    [TestMethod]
    public void FirstRunCreatesOnlyAnInactiveDefault()
    {
        var library = new ProfileLibrary(root);
        var first = library.OpenAtStartup(null);
        Assert.IsFalse(first.Recovered);
        Assert.AreEqual(ProfileLibrary.DefaultName, first.Name);
        Assert.HasCount(1, Directory.GetFiles(root));
        Assert.IsEmpty(first.Profile.ButtonMacros);
        Assert.IsTrue(ProfileCompiler.Compile(first.Profile).MacroBindings.Values.All(x => x.Kind == OutputKind.Disabled));
    }

    [TestMethod]
    public void InvalidJsonSurvivesRecoveryWithoutOverwritingExistingProfiles()
    {
        var library = new ProfileLibrary(root);
        File.WriteAllText(library.PathFor("default"), "{");
        library.Save("Recovery", BridgeProfile.CreateDefault());
        var result = library.OpenAtStartup("default");
        Assert.IsTrue(result.Recovered);
        Assert.AreEqual("Recovery (2)", result.Name);
        Assert.AreEqual("{", File.ReadAllText(library.PathFor("default")));
        Assert.IsTrue(library.Exists(result.Name));
    }

    [TestMethod]
    public void LongNamesKeepTheirDistinctSuffixes()
    {
        var library = new ProfileLibrary(root);
        var name = new string('a', 80);
        library.Save(name, BridgeProfile.CreateDefault());
        var copy = library.UniqueName(name);
        Assert.AreEqual(80, copy.Length);
        Assert.EndsWith(" (2)", copy);
        library.Save(copy, BridgeProfile.CreateDefault());
        Assert.EndsWith(" (3)", library.UniqueName(name));
    }

    [TestMethod]
    public void PrivateImportPathsAreNeverStored()
    {
        var xml = XDocument.Parse("<DS4Windows><Control><Macro><L3>261/320/261</L3></Macro></Control></DS4Windows>");
        var imported = Ds4ProfileImporter.Import("Sample", Path.Combine(root, "sensitive-folder", "Sample.xml"), xml);
        var library = new ProfileLibrary(root);
        library.Save("Sample", imported.Profile);
        Assert.DoesNotContain("sensitive-folder", File.ReadAllText(library.PathFor("Sample")));
        Assert.HasCount(1, library.LoadOrCreate("Sample").ButtonMacros);
    }

    [TestMethod]
    public void ReservedDeviceNamesAreRejected()
    {
        Assert.ThrowsExactly<ArgumentException>(() => ProfileLibrary.SafeName("NUL"));
        Assert.ThrowsExactly<ArgumentException>(() => ProfileLibrary.SafeName("com1.anything"));
    }
}
