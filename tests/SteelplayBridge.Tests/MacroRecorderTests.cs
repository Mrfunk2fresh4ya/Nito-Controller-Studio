using Microsoft.VisualStudio.TestTools.UnitTesting;
using SteelplayBridge.Profiles;

namespace SteelplayBridge.Tests;

[TestClass]
public sealed class MacroRecorderTests
{
    private static NormalizedInputState Pad(ControllerButtons buttons) =>
        new(true, 0, 1, buttons, 0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow);

    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    [TestMethod]
    public void RecordsTransitionsWithMeasuredWaitsAndReleasesHeldButtonsAtEnd()
    {
        var recorder = new MacroRecorder();
        recorder.Begin(ControllerButtons.None, Ms(1000));

        recorder.Observe(Pad(ControllerButtons.South), Ms(1008));
        recorder.Observe(Pad(ControllerButtons.South), Ms(1016));
        recorder.Observe(Pad(ControllerButtons.None), Ms(1040));
        recorder.Observe(Pad(ControllerButtons.DPadDown), Ms(1100));
        var steps = recorder.End();

        CollectionAssert.AreEqual(new RecordedMacroStep[]
        {
            new("ButtonDown", "VirtualButtonSouth", 0),
            new("Wait", "", 32),
            new("ButtonUp", "VirtualButtonSouth", 0),
            new("Wait", "", 60),
            new("ButtonDown", "DPadDown", 0),
            new("ButtonUp", "DPadDown", 0)
        }, steps);
        Assert.IsFalse(recorder.IsRecording);
    }

    [TestMethod]
    public void RecordedStepsPlayBackThroughTheCompiler()
    {
        var recorder = new MacroRecorder();
        recorder.Begin(ControllerButtons.None, Ms(0));
        recorder.Observe(Pad(ControllerButtons.West | ControllerButtons.North), Ms(8));
        recorder.Observe(Pad(ControllerButtons.None), Ms(24));

        var profile = BridgeProfile.CreateDefault();
        profile.ButtonMacros["LeftShoulder"] = new RecordedMacro("LeftShoulder", recorder.End());

        Assert.IsEmpty(ProfileValidator.Validate(profile));
        Assert.AreEqual(OutputKind.Disabled, ProfileCompiler.Compile(profile).PrimaryMappings[ControllerButtons.LeftShoulder].Kind);
    }

    [TestMethod]
    public void RecordsLeftStickMotionAsDPadLikeDs4Macros()
    {
        var recorder = new MacroRecorder();
        recorder.Begin(ControllerButtons.None, Ms(0));
        NormalizedInputState Stick(float x, ControllerButtons b = ControllerButtons.None) => Pad(b) with { LeftX = x };

        recorder.Observe(Stick(-1), Ms(10));                       // back
        recorder.Observe(Stick(0), Ms(60));
        recorder.Observe(Stick(-1), Ms(100));                      // back
        recorder.Observe(Stick(-1, ControllerButtons.South), Ms(150)); // + 3 (Cross)
        recorder.Observe(Stick(0), Ms(220));
        recorder.Observe(Stick(-0.3f), Ms(260));                   // below the 55/127 threshold: ignored
        var steps = recorder.End();

        CollectionAssert.AreEqual(BackBackThree, steps.Where(x => x.Kind != "Wait").Select(x => x.Kind[6..] + " " + x.Action).ToArray());
    }

    private static readonly string[] BackBackThree =
        ["Down DPadLeft", "Up DPadLeft", "Down DPadLeft", "Down VirtualButtonSouth", "Up DPadLeft", "Up VirtualButtonSouth"];

    [TestMethod]
    public void StopsAtTheStepLimit()
    {
        var recorder = new MacroRecorder();
        recorder.Begin(ControllerButtons.None, Ms(0));
        for (var i = 1; i < 400; i++)
            recorder.Observe(Pad(i % 2 == 1 ? ControllerButtons.South : ControllerButtons.None), Ms(i * 10));

        Assert.IsFalse(recorder.IsRecording);
        Assert.HasCount(MacroTimeline.MaxSteps, recorder.End());
    }
}
