using Microsoft.VisualStudio.TestTools.UnitTesting;
using SteelplayBridge.Output;
using SteelplayBridge.Profiles;

namespace SteelplayBridge.Tests;

[TestClass]
public sealed class OutputCoordinatorTests
{
    [TestMethod]
    public void BuildReportAppliesPrimaryMappingAndTransforms()
    {
        var profile = ProfileCompiler.Compile(BridgeProfile.CreateDefault());
        var input = Input(ControllerButtons.South | ControllerButtons.RightShoulder) with
        {
            LeftX = 0.5f,
            LeftY = -0.5f,
            LeftTrigger = 0.5f
        };

        var report = OutputCoordinator.BuildReport(profile, input, []);

        Assert.AreEqual(ControllerButtons.South | ControllerButtons.RightShoulder, report.Buttons);
        Assert.AreEqual(128, report.LeftTrigger);
        Assert.AreEqual(16384, report.LeftThumbX);
        Assert.AreEqual(-16384, report.LeftThumbY);
    }

    [TestMethod]
    public void ShiftLayerOverridesPrimaryMapping()
    {
        var raw = BridgeProfile.CreateDefault();
        raw.ShiftButton = "Back";
        raw.ShiftMappings["South"] = "VirtualButtonB";
        var profile = ProfileCompiler.Compile(raw);

        var report = OutputCoordinator.BuildReport(profile, Input(ControllerButtons.Back | ControllerButtons.South), []);

        Assert.AreNotEqual(ControllerButtons.South, report.Buttons & ControllerButtons.South);
        Assert.AreEqual(ControllerButtons.East, report.Buttons & ControllerButtons.East);
    }

    [TestMethod]
    public void OpposingDigitalDirectionsResolveToNeutral()
    {
        var raw = BridgeProfile.CreateDefault();
        raw.PrimaryMappings["South"] = "DPadLeft";
        raw.PrimaryMappings["East"] = "DPadRight";
        var profile = ProfileCompiler.Compile(raw);

        var report = OutputCoordinator.BuildReport(profile, Input(ControllerButtons.South | ControllerButtons.East), []);

        Assert.AreEqual(ControllerButtons.None, report.Buttons & (ControllerButtons.DPadLeft | ControllerButtons.DPadRight));
    }

    [TestMethod]
    public void ScheduledVirtualActionsAreMergedIntoReport()
    {
        var profile = ProfileCompiler.Compile(BridgeProfile.CreateDefault());
        var report = OutputCoordinator.BuildReport(profile, Input(ControllerButtons.None),
            [new OutputAction(OutputKind.VirtualButton, ControllerButtons.North)]);

        Assert.AreEqual(ControllerButtons.North, report.Buttons & ControllerButtons.North);
    }

    private static NormalizedInputState Input(ControllerButtons buttons) => new(true, 0, 1, buttons,
        0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow);
}
