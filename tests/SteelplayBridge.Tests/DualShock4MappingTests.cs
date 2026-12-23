using Microsoft.VisualStudio.TestTools.UnitTesting;
using SteelplayBridge.Output;

namespace SteelplayBridge.Tests;

[TestClass]
public sealed class DualShock4MappingTests
{
    [TestMethod]
    public void NeutralReportIsCentredWithNoButtons()
    {
        Assert.AreEqual(DualShock4Report.Neutral, DualShock4Mapping.FromReport(X360ControllerReport.Neutral));
    }

    [TestMethod]
    public void FaceButtonsFollowDs4WindowsLayout()
    {
        var report = X360ControllerReport.Neutral with
        {
            Buttons = ControllerButtons.South | ControllerButtons.East | ControllerButtons.West | ControllerButtons.North
                | ControllerButtons.LeftShoulder | ControllerButtons.Start | ControllerButtons.Back | ControllerButtons.RightStick
        };

        var ds4 = DualShock4Mapping.FromReport(report);

        Assert.AreEqual(DualShock4Buttons.Cross | DualShock4Buttons.Circle | DualShock4Buttons.Square | DualShock4Buttons.Triangle
            | DualShock4Buttons.L1 | DualShock4Buttons.Options | DualShock4Buttons.Share | DualShock4Buttons.R3, ds4.Buttons);
    }

    [TestMethod]
    public void TriggersAreAnalogAndSetDigitalBits()
    {
        var ds4 = DualShock4Mapping.FromReport(X360ControllerReport.Neutral with { LeftTrigger = 255, RightTrigger = 0 });

        Assert.AreEqual(255, ds4.LeftTrigger);
        Assert.AreEqual(DualShock4Buttons.L2, ds4.Buttons);
    }

    [TestMethod]
    public void StickYIsInvertedForDs4AndExtremesReachTheEnds()
    {
        var up = DualShock4Mapping.FromReport(X360ControllerReport.Neutral with { LeftThumbY = short.MaxValue, LeftThumbX = short.MinValue });
        var down = DualShock4Mapping.FromReport(X360ControllerReport.Neutral with { RightThumbY = short.MinValue, RightThumbX = short.MaxValue });

        Assert.AreEqual(0, up.LeftY);
        Assert.AreEqual(0, up.LeftX);
        Assert.AreEqual(255, down.RightY);
        Assert.AreEqual(255, down.RightX);
    }

    [TestMethod]
    public void DPadBecomesEightWayHat()
    {
        DualShock4Hat Hat(ControllerButtons b) => DualShock4Mapping.FromReport(X360ControllerReport.Neutral with { Buttons = b }).Hat;

        Assert.AreEqual(DualShock4Hat.North, Hat(ControllerButtons.DPadUp));
        Assert.AreEqual(DualShock4Hat.SouthWest, Hat(ControllerButtons.DPadDown | ControllerButtons.DPadLeft));
        Assert.AreEqual(DualShock4Hat.NorthEast, Hat(ControllerButtons.DPadUp | ControllerButtons.DPadRight));
        Assert.AreEqual(DualShock4Hat.East, Hat(ControllerButtons.DPadRight));
        Assert.AreEqual(DualShock4Hat.None, Hat(ControllerButtons.DPadLeft | ControllerButtons.DPadRight));
    }
}
