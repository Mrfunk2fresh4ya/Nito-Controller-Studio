using Microsoft.VisualStudio.TestTools.UnitTesting;
using SteelplayBridge.Output;
using SteelplayBridge.Profiles;

namespace SteelplayBridge.Tests;

[TestClass]
public sealed class MacroPlaybackTests
{
    private static readonly OutputAction A = new(OutputKind.VirtualButton, ControllerButtons.South);
    private static readonly OutputAction B = new(OutputKind.VirtualButton, ControllerButtons.East);

    private static MacroTimeline Tap(OutputAction action, int holdMs, int repeat = 1) => new("tap",
        [MacroStep.ButtonDown(action), MacroStep.Wait(TimeSpan.FromMilliseconds(holdMs)), MacroStep.ButtonUp(action)], repeat);

    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    [TestMethod]
    public void OverlappingInstancesDoNotReleaseEachOthersButtons()
    {
        var scheduler = new MacroScheduler();
        scheduler.Start(Tap(A, 100), Ms(0));
        scheduler.Tick(Ms(0));
        scheduler.Start(Tap(A, 100), Ms(50));
        scheduler.Tick(Ms(50));

        scheduler.Tick(Ms(100)); // first instance releases A; second still holds it

        CollectionAssert.Contains(scheduler.ActiveOutputs.ToArray(), A);
        scheduler.Tick(Ms(150));
        Assert.IsEmpty(scheduler.ActiveOutputs);
    }

    [TestMethod]
    public void PressAndReleaseInOneTickAreSplitAcrossTicksWithoutDrift()
    {
        var scheduler = new MacroScheduler();
        scheduler.Start(new MacroTimeline("fast",
            [MacroStep.ButtonDown(A), MacroStep.ButtonUp(A), MacroStep.Wait(Ms(10)), MacroStep.ButtonDown(B), MacroStep.ButtonUp(B)], 1), Ms(0));

        scheduler.Tick(Ms(0));
        CollectionAssert.AreEqual(new[] { A }, scheduler.ActiveOutputs.ToArray()); // the press is visible for a report
        scheduler.Tick(Ms(1));
        Assert.IsEmpty(scheduler.ActiveOutputs);
        scheduler.Tick(Ms(10)); // B stays on its original 10 ms schedule
        CollectionAssert.AreEqual(new[] { B }, scheduler.ActiveOutputs.ToArray());
    }

    [TestMethod]
    public void MacroEndReleasesAnythingLeftHeld()
    {
        var scheduler = new MacroScheduler();
        scheduler.Start(new MacroTimeline("held", [MacroStep.ButtonDown(A), MacroStep.Wait(Ms(20))], 1), Ms(0));

        scheduler.Tick(Ms(0));
        scheduler.Tick(Ms(19));
        CollectionAssert.Contains(scheduler.ActiveOutputs.ToArray(), A);
        scheduler.Tick(Ms(20));
        Assert.IsEmpty(scheduler.ActiveOutputs);
        Assert.AreEqual(0, scheduler.RunningCount);
    }

    [TestMethod]
    public void RepeatWhileHeldRepeatsWithGapAndStopsAfterCurrentPass()
    {
        var scheduler = new MacroScheduler();
        scheduler.Start(Tap(A, 30), Ms(0), "RightStickLeft", repeatWhileHeld: true);
        var presses = 0;
        for (var t = 0; t <= 300; t++)
        {
            if (t == 200) scheduler.ReleaseTrigger("RightStickLeft");
            presses += scheduler.Tick(Ms(t)).Count(_ => scheduler.ActiveOutputs.Contains(A));
        }

        // Passes start at 0, 80, 160 (30 ms hold + 50 ms gap); release at 200 lets the 160 pass finish.
        Assert.AreEqual(3, presses);
        Assert.IsEmpty(scheduler.ActiveOutputs);
        Assert.AreEqual(0, scheduler.RunningCount);
    }

    [TestMethod]
    public void SpeedPercentScalesWaits()
    {
        var scheduler = new MacroScheduler { SpeedPercent = 200 };
        scheduler.Start(Tap(A, 100), Ms(0));
        scheduler.Tick(Ms(0));

        scheduler.Tick(Ms(49));
        CollectionAssert.Contains(scheduler.ActiveOutputs.ToArray(), A);
        scheduler.Tick(Ms(50));
        Assert.IsEmpty(scheduler.ActiveOutputs);
    }

    [TestMethod]
    public void AnalogMacroOutputsOverrideSticksAndTriggers()
    {
        var profile = ProfileCompiler.Compile(BridgeProfile.CreateDefault());
        var input = new NormalizedInputState(true, 0, 1, ControllerButtons.None, 0.3f, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow);

        var report = OutputCoordinator.BuildReport(profile, input,
            [OutputAction.ForAnalog(AnalogOutput.RightTrigger), OutputAction.ForAnalog(AnalogOutput.LeftStickLeft),
             OutputAction.ForAnalog(AnalogOutput.RightStickUp)]);

        Assert.AreEqual(255, report.RightTrigger);
        Assert.AreEqual(short.MinValue, report.LeftThumbX);
        Assert.AreEqual(short.MaxValue, report.RightThumbY);
    }

    [TestMethod]
    public void StickDirectionMacroSourceNeutralizesItsAxisLikeDs4Windows()
    {
        var bridge = BridgeProfile.CreateDefault();
        bridge.ButtonMacros["LeftStickLeft"] = new RecordedMacro("LeftStickLeft", [new("ButtonDown", "DPadUp", 0), new("ButtonUp", "DPadUp", 0)]);
        bridge.ButtonMacros["LeftTrigger"] = new RecordedMacro("LeftTrigger", [new("ButtonDown", "DPadUp", 0), new("ButtonUp", "DPadUp", 0)]);
        var profile = ProfileCompiler.Compile(bridge);
        var input = new NormalizedInputState(true, 0, 1, ControllerButtons.None, -1, 0.8f, 0, 0, 1, 0, DateTimeOffset.UtcNow);

        var report = OutputCoordinator.BuildReport(profile, input, []);

        Assert.AreEqual(0, report.LeftThumbX);
        Assert.AreNotEqual(0, report.LeftThumbY);
        Assert.AreEqual(0, report.LeftTrigger);
    }

    [TestMethod]
    public void RuntimePlaysHoldMacroWhileStickIsHeldAndHonorsDs4Threshold()
    {
        var clock = new Clock();
        var bridge = BridgeProfile.CreateDefault();
        bridge.ButtonMacros["RightStickLeft"] = new RecordedMacro("RightStickLeft",
            [new("ButtonDown", "VirtualButtonEast", 0), new("Wait", "", 20), new("ButtonUp", "VirtualButtonEast", 0)],
            Playback: RecordedMacro.RepeatWhileHeld);
        var input = new FakeInput(new(true, 0, 1, ControllerButtons.None, 0, 0, -0.42f, 0, 0, 0, DateTimeOffset.UtcNow));
        var output = new ReportOutput();
        var runtime = new BridgeRuntime(input, output, 0, ProfileCompiler.Compile(bridge), bridge.ButtonMacros.Values, timeProvider: clock);

        runtime.ProcessOnce();
        Assert.AreEqual(ControllerButtons.None, output.Reports[^1].Buttons & ControllerButtons.East, "below 55/127 is not pressed");

        input.State = input.State with { RightX = -0.45f };
        var pressedTicks = 0;
        for (clock.Elapsed = 1; clock.Elapsed <= 200; clock.Elapsed++)
        {
            runtime.ProcessOnce();
            if ((output.Reports[^1].Buttons & ControllerButtons.East) != 0) pressedTicks++;
        }
        Assert.IsGreaterThanOrEqualTo(40, pressedTicks, "repeated while held");
        Assert.AreEqual(0, output.Reports[^1].RightThumbX, "the stick axis is replaced by its macro");

        input.State = input.State with { RightX = 0 };
        for (; clock.Elapsed <= 300; clock.Elapsed++) runtime.ProcessOnce();
        Assert.AreEqual(ControllerButtons.None, output.Reports[^1].Buttons & ControllerButtons.East);
    }

    [TestMethod]
    public void ChordActivationBecomesATapInsteadOfFaultingTheRemapper()
    {
        var clock = new Clock();
        var bridge = BridgeProfile.CreateDefault();
        bridge.Macros["M2"] = new([2, 3], "VirtualButtonA");
        var input = new FakeInput(new(true, 0, 1, ControllerButtons.DPadDown, 0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow));
        var output = new ReportOutput();
        var runtime = new BridgeRuntime(input, output, 0, ProfileCompiler.Compile(bridge), [], timeProvider: clock);

        runtime.ProcessOnce();
        clock.Elapsed = 10;
        input.State = input.State with { Buttons = ControllerButtons.DPadDown | ControllerButtons.DPadUp };
        runtime.ProcessOnce();

        Assert.AreEqual(BridgeRuntimeState.Running, runtime.Status);
        Assert.AreEqual(ControllerButtons.South, output.Reports[^1].Buttons & ControllerButtons.South);
        clock.Elapsed = 10 + (long)BridgeRuntime.ChordTapDuration.TotalMilliseconds;
        runtime.ProcessOnce();
        Assert.AreEqual(ControllerButtons.None, output.Reports[^1].Buttons & ControllerButtons.South);
    }

    [TestMethod]
    public void WirelessDropKeepsPadConnectedNeutralAndResumesInstantly()
    {
        var clock = new Clock();
        var bridge = BridgeProfile.CreateDefault();
        bridge.ButtonMacros["RightStickLeft"] = new RecordedMacro("RightStickLeft",
            [new("ButtonDown", "VirtualButtonSouth", 0), new("Wait", "", 500), new("ButtonUp", "VirtualButtonSouth", 0)]);
        var input = new FakeInput(new(true, 0, 1, ControllerButtons.None, 0, 0, -1, 0, 0, 0, DateTimeOffset.UtcNow));
        var output = new ReportOutput();
        var runtime = new BridgeRuntime(input, output, 0, ProfileCompiler.Compile(bridge), bridge.ButtonMacros.Values, timeProvider: clock);

        runtime.ProcessOnce();
        Assert.AreEqual(ControllerButtons.South, output.Reports[^1].Buttons & ControllerButtons.South, "macro holding Cross");

        input.State = input.State with { IsConnected = false };
        clock.Elapsed = 20; runtime.ProcessOnce();
        clock.Elapsed = 40; runtime.ProcessOnce();

        Assert.IsTrue(runtime.InputDropped);
        Assert.AreEqual(BridgeRuntimeState.Running, runtime.Status, "a drop does not stop the remapper");
        Assert.IsFalse(output.Detached, "the virtual pad stays plugged in");
        Assert.AreEqual(ControllerButtons.None, output.Reports[^1].Buttons, "nothing stuck during the drop");

        input.State = input.State with { IsConnected = true, RightX = 0, Buttons = ControllerButtons.West };
        clock.Elapsed = 41; runtime.ProcessOnce();
        Assert.IsFalse(runtime.InputDropped);
        Assert.AreEqual(ControllerButtons.West, output.Reports[^1].Buttons & ControllerButtons.West, "input resumes on the first sample back");
        Assert.AreEqual(ControllerButtons.None, output.Reports[^1].Buttons & ControllerButtons.South, "cancelled macro does not resume");
    }

    [TestMethod]
    public void OutputFailureLeavesRuntimeFaultedAndRestartRefused()
    {
        var output = new ReportOutput { FailNext = true };
        var runtime = new BridgeRuntime(new FakeInput(new(true, 0, 1, ControllerButtons.None, 0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow)),
            output, 0, ProfileCompiler.Compile(BridgeProfile.CreateDefault()), []);

        Assert.ThrowsExactly<IOException>(runtime.ProcessOnce);

        Assert.AreEqual(BridgeRuntimeState.Faulted, runtime.Status);
        Assert.IsInstanceOfType<IOException>(runtime.Fault);
        Assert.IsTrue(output.Detached);
        Assert.ThrowsExactly<InvalidOperationException>(runtime.Start);
    }

    [TestMethod]
    public void HostRunsTheRuntimeNearOneKilohertzAndStopsCleanly()
    {
        var output = new ReportOutput();
        var runtime = new BridgeRuntime(new FakeInput(new(true, 0, 1, ControllerButtons.None, 0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow)),
            output, 0, ProfileCompiler.Compile(BridgeProfile.CreateDefault()), []);
        using var host = new BridgeHost(runtime);

        host.Start();
        Thread.Sleep(300);
        host.Stop();

        Assert.IsGreaterThanOrEqualTo(100L, host.Ticks, "ticks in 300 ms");
        Assert.AreEqual(BridgeRuntimeState.Stopped, runtime.Status);
        Assert.IsTrue(output.Detached);
    }

    [TestMethod]
    public void HostStopsItsLoopWhenTheRuntimeFaults()
    {
        var output = new ReportOutput { FailNext = true };
        var runtime = new BridgeRuntime(new FakeInput(new(true, 0, 1, ControllerButtons.None, 0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow)),
            output, 0, ProfileCompiler.Compile(BridgeProfile.CreateDefault()), []);
        using var host = new BridgeHost(runtime);

        host.Start();
        for (var i = 0; i < 100 && runtime.Status != BridgeRuntimeState.Faulted; i++) Thread.Sleep(10);

        Assert.AreEqual(BridgeRuntimeState.Faulted, runtime.Status);
        Assert.IsFalse(host.IsRunning);
        Assert.IsNotNull(host.Fault);
    }

    [TestMethod]
    public void ReconnectedControllerReportsFreshPacket()
    {
        var connected = true;
        var reader = new XInputReader((uint _, out XInputStateRaw raw) =>
        {
            raw = new XInputStateRaw(0, 0, 0, 0, 0, 0, 0, 0);
            return connected ? XInputResult.Connected : XInputResult.Disconnected;
        });

        Assert.IsTrue(reader.Read(0).PacketChanged);
        Assert.IsFalse(reader.Read(0).PacketChanged);
        connected = false;
        reader.Read(0);
        connected = true;

        Assert.IsTrue(reader.Read(0).PacketChanged);
    }

    [TestMethod]
    public void VigemControllerSkipsIdenticalReports()
    {
        var backend = new CountingBackend();
        var controller = new VigemController(backend);
        controller.Attach();
        var report = X360ControllerReport.Neutral with { Buttons = ControllerButtons.South };

        controller.UpdateReport(report);
        controller.UpdateReport(report);
        controller.UpdateReport(X360ControllerReport.Neutral);

        Assert.AreEqual(3, backend.Submits); // attach neutral is internal to the backend; two changes submitted
    }

    private sealed class CountingBackend : IVigemBackend
    {
        public int Submits { get; private set; }
        public VirtualControllerPreflight Preflight() => new(true, "ok", new(true, false));
        public void Attach() => Submits++;
        public void Submit(X360ControllerReport report) => Submits++;
        public void Detach() { }
        public void Dispose() { }
    }

    private sealed class FakeInput(NormalizedInputState state) : IInputSource
    {
        public NormalizedInputState State { get; set; } = state;
        public NormalizedInputState Read(uint userIndex) => State;
    }

    private sealed class ReportOutput : IVirtualReportOutput
    {
        public bool FailNext { get; set; }
        public bool Detached { get; private set; }
        public List<X360ControllerReport> Reports { get; } = [];
        public void UpdateInput(NormalizedInputState state) => throw new NotSupportedException();
        public void UpdateReport(X360ControllerReport report)
        {
            if (FailNext) { FailNext = false; throw new IOException("bus lost"); }
            Reports.Add(report);
        }
        public void Activate(MacroActivation activation) => throw new NotSupportedException();
        public void Detach() => Detached = true;
    }

    private sealed class Clock : TimeProvider
    {
        public long Elapsed;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Elapsed;
    }
}
