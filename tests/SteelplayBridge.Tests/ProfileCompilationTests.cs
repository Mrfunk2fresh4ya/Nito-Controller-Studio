using Microsoft.VisualStudio.TestTools.UnitTesting;
using SteelplayBridge.Profiles;

namespace SteelplayBridge.Tests;

[TestClass]
public sealed class ProfileCompilationTests
{
    [TestMethod]
    public void DefaultProfileCompilesWithVersionedControllerMappingsAndDesktopOutputDisabled()
    {
        var profile = BridgeProfile.CreateDefault();

        var compiled = ProfileCompiler.Compile(profile);

        Assert.AreEqual(2, profile.SchemaVersion);
        Assert.IsFalse(compiled.AllowDesktopOutput);
        Assert.AreEqual(OutputKind.VirtualButton, compiled.PrimaryMappings[ControllerButtons.South].Kind);
        Assert.AreEqual(ControllerButtons.South, compiled.PrimaryMappings[ControllerButtons.South].Button);
        Assert.AreEqual(OutputKind.Disabled, compiled.MacroBindings["M1"].Kind);
        Assert.IsTrue(compiled.MacroBindings.Values.All(action => action.Kind == OutputKind.Disabled));
        Assert.IsEmpty(profile.ButtonMacros);
    }

    [TestMethod]
    public void ProfileValidatorRejectsUnsupportedSchemaAndKeyboardWhenDesktopOutputDisabled()
    {
        var profile = BridgeProfile.CreateDefault();
        profile.SchemaVersion = 99;
        profile.Macros["M1"] = new MacroBinding([1], "Key:Space");

        var errors = ProfileValidator.Validate(profile);

        Assert.IsTrue(errors.Contains("SchemaVersion must be 2."));
        Assert.IsTrue(errors.Contains("M1 uses desktop output but AllowDesktopOutput is false."));
    }

    [TestMethod]
    public void ProfileCompilerRejectsInvalidPhysicalMappingTarget()
    {
        var profile = BridgeProfile.CreateDefault();
        profile.PrimaryMappings["South"] = "VirtualButtonLaunch";

        var error = Assert.ThrowsExactly<InvalidDataException>(() => ProfileCompiler.Compile(profile));

        StringAssert.Contains(error.Message, "South uses unsupported output action 'VirtualButtonLaunch'.");
    }
}
