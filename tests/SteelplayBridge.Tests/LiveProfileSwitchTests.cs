using Microsoft.VisualStudio.TestTools.UnitTesting;
using SteelplayBridge.Output;
using SteelplayBridge.Profiles;

namespace SteelplayBridge.Tests;

[TestClass]
public sealed class LiveProfileSwitchTests
{
    [TestMethod]
    public void SwapProfileKeepsPadAttachedAndDoesNotFireHeldSources()
    {
        var clock = new Clock();
        var first = BridgeProfile.CreateDefault();
        var second = BridgeProfile.CreateDefault();
        second.ButtonMacros["LeftShoulder"] = new RecordedMacro("LeftShoulder",
            [new("ButtonDown", "VirtualButtonNorth", 0), new("Wait", "", 30), new("ButtonUp", "VirtualButtonNorth", 0)]);
        var input = new FakeInput(new(true, 0, 1, ControllerButtons.LeftShoulder, 0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow));
        var output = new ReportOutput();
        var runtime = new BridgeRuntime(input, output, 0, ProfileCompiler.Compile(first), [], timeProvider: clock);
        runtime.ProcessOnce();

        runtime.SwapProfile(ProfileCompiler.Compile(second), second.ButtonMacros.Values);
        clock.Elapsed = 1;
        runtime.ProcessOnce();

        Assert.AreEqual(0, output.Detaches);
        Assert.AreEqual(BridgeRuntimeState.Running, runtime.Status);
        Assert.AreEqual(ControllerButtons.None, output.Reports[^1].Buttons & ControllerButtons.North, "held source must not fire on swap");
        Assert.AreEqual(ControllerButtons.None, output.Reports[^1].Buttons & ControllerButtons.LeftShoulder, "new profile unbinds L1");

        input.State = input.State with { Buttons = ControllerButtons.None };
        clock.Elapsed = 2; runtime.ProcessOnce();
        input.State = input.State with { Buttons = ControllerButtons.LeftShoulder };
        clock.Elapsed = 3; runtime.ProcessOnce();
        Assert.AreEqual(ControllerButtons.North, output.Reports[^1].Buttons & ControllerButtons.North, "fresh press plays the new macro");
    }

    private sealed class FakeInput(NormalizedInputState state) : IInputSource
    {
        public NormalizedInputState State { get; set; } = state;
        public NormalizedInputState Read(uint userIndex) => State;
    }

    private sealed class ReportOutput : IVirtualReportOutput
    {
        public int Detaches { get; private set; }
        public List<X360ControllerReport> Reports { get; } = [];
        public void UpdateInput(NormalizedInputState state) => throw new NotSupportedException();
        public void UpdateReport(X360ControllerReport report) => Reports.Add(report);
        public void Activate(MacroActivation activation) { }
        public void Detach() => Detaches++;
    }

    private sealed class Clock : TimeProvider
    {
        public long Elapsed;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Elapsed;
    }
}
