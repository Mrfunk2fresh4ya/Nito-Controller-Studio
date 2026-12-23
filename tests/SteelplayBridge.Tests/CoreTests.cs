using Microsoft.VisualStudio.TestTools.UnitTesting;
using SteelplayBridge;
using SteelplayBridge.Output;
using SteelplayBridge.Profiles;
using System.Text.Json;

namespace SteelplayBridge.Tests;

[TestClass]
public sealed class CoreTests
{
    [TestMethod]
    public void ButtonTrackerReportsOnlyNewPresses()
    {
        var tracker = new ButtonTracker();
        Assert.AreEqual((ushort)0, tracker.Update(0));
        Assert.AreEqual((ushort)0x1000, tracker.Update(0x1000));
        Assert.AreEqual((ushort)0, tracker.Update(0x1000));
        Assert.AreEqual((ushort)0, tracker.Update(0));
        Assert.AreEqual((ushort)0x1000, tracker.Update(0x1000));
    }

    [TestMethod]
    public void MacroMatcherRecognizesOrderedSequence()
    {
        var matcher = new MacroMatcher(new ushort[] { 1, 2, 4 });
        Assert.IsFalse(matcher.Observe(1));
        Assert.IsFalse(matcher.Observe(2));
        Assert.IsTrue(matcher.Observe(4));
    }

    [TestMethod]
    public void DefaultProfileContainsFourRearPaddleBindings()
    {
        var profile = BridgeProfile.CreateDefault();
        Assert.HasCount(4, profile.Macros);
        profile.Macros["M2"] = new MacroBinding(new ushort[] { 2, 3 }, "VirtualButtonA");
        Assert.AreEqual("VirtualButtonA", profile.Macros["M2"].OutputAction);
    }

    [TestMethod]
    public void ProfileValidatorRejectsUnknownActionsAndInvalidTimeout()
    {
        var profile = BridgeProfile.CreateDefault();
        profile.SequenceTimeoutMs = 0;
        profile.Macros["M1"] = new MacroBinding(new ushort[] { 1 }, "LaunchMissile");

        var errors = ProfileValidator.Validate(profile);

        Assert.IsTrue(errors.Contains("SequenceTimeoutMs must be between 1 and 2000 ms."));
        Assert.IsTrue(errors.Contains("M1 uses unsupported output action 'LaunchMissile'."));
    }

    [TestMethod]
    public void ProfileStoreDoesNotOverwriteMalformedProfile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"steelplay-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, "{ malformed");
            Assert.Throws<JsonException>(() => ProfileStore.Load(path));
            Assert.AreEqual("{ malformed", File.ReadAllText(path));
            Assert.IsFalse(File.Exists(path + ".invalid"));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".invalid");
        }
    }

    [TestMethod]
    public void MacroEngineRecognizesChordAndResetsAfterTimeout()
    {
        var engine = new MacroEngine(new[]
        {
            new MacroDefinition("M2", new[] { new ButtonChord(0x1000), new ButtonChord(0x3000) }, "VirtualButtonA")
        }, TimeSpan.FromMilliseconds(100));

        Assert.IsFalse(engine.Observe(0x1000, TimeSpan.Zero).Any());
        Assert.AreEqual("VirtualButtonA", engine.Observe(0x3000, TimeSpan.FromMilliseconds(50)).Single().OutputAction);
        Assert.IsFalse(engine.Observe(0, TimeSpan.FromMilliseconds(150)).Any());
        Assert.IsFalse(engine.Observe(0x1000, TimeSpan.FromMilliseconds(200)).Any());
        Assert.IsFalse(engine.Observe(0x3000, TimeSpan.FromMilliseconds(350)).Any());
    }

    [TestMethod]
    public void InputStateExposesNamedButtonsAndConnection()
    {
        var state = new NormalizedInputState(true, 2, 7, ControllerButtons.South | ControllerButtons.East,
            0.25f, -0.5f, 0.1f, -0.2f, 0.75f, 0.4f, DateTimeOffset.UtcNow);

        Assert.IsTrue(state.IsConnected);
        Assert.IsTrue(state.IsPressed(ControllerButtons.South));
        Assert.IsTrue(state.IsPressed(ControllerButtons.East));
        Assert.IsFalse(state.IsPressed(ControllerButtons.West));
    }

    [TestMethod]
    public void XInputReaderReportsDisconnectedSlotsWithoutThrowing()
    {
        var reader = new XInputReader((uint _, out XInputStateRaw raw) => { raw = default; return XInputResult.Disconnected; });

        var state = reader.Read(3);

        Assert.IsFalse(state.IsConnected);
        Assert.AreEqual((uint)3, state.UserIndex);
    }

    [TestMethod]
    public void RuntimeForwardsInputAndMacroActivationAndStopsOnDisconnect()
    {
        var input = new FakeInput(new NormalizedInputState(true, 0, 1, ControllerButtons.South,
            0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow));
        var output = new RecordingOutput();
        var runtime = new BridgeRuntime(input, output, 0, new[]
        {
            new MacroDefinition("M1", new[] { new ButtonChord((ushort)ControllerButtons.South) }, "VirtualButtonA")
        });

        runtime.ProcessOnce();
        input.State = input.State with { IsConnected = false };
        runtime.ProcessOnce();

        Assert.AreEqual(1, output.InputUpdates);
        Assert.AreEqual(1, output.Activations);
        Assert.IsTrue(output.Detached);
    }

    [TestMethod]
    public void RuntimeExecutesRecordedButtonMacroThroughReportOutput()
    {
        var clock = new Clock();
        var profile = BridgeProfile.CreateDefault();
        profile.PrimaryMappings["LeftStick"] = "Unassigned";
        profile.ButtonMacros["LeftStick"] = new RecordedMacro("LeftStick",
        [
            new("ButtonDown", "DPadDown", 0),
            new("Wait", "", 46),
            new("ButtonUp", "DPadDown", 0)
        ]);
        var input = new FakeInput(new NormalizedInputState(true, 0, 1, ControllerButtons.LeftStick,
            0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow));
        var output = new RecordingReportOutput();
        var runtime = new BridgeRuntime(input, output, 0, ProfileCompiler.Compile(profile), profile.ButtonMacros.Values, timeProvider: clock);

        runtime.ProcessOnce();
        clock.Elapsed = 45;
        runtime.ProcessOnce();
        clock.Elapsed = 46;
        runtime.ProcessOnce();

        Assert.HasCount(3, output.Reports);
        Assert.AreEqual(ControllerButtons.DPadDown, output.Reports[0].Buttons & ControllerButtons.DPadDown);
        Assert.AreEqual(ControllerButtons.None, output.Reports[0].Buttons & ControllerButtons.LeftStick);
        Assert.AreEqual(ControllerButtons.DPadDown, output.Reports[1].Buttons & ControllerButtons.DPadDown);
        Assert.AreEqual(ControllerButtons.None, output.Reports[2].Buttons & ControllerButtons.DPadDown);
    }

    [TestMethod]
    public void RuntimeStartsRecordedMacroFromStickDirection()
    {
        var profile = BridgeProfile.CreateDefault();
        profile.ButtonMacros["LeftStickRight"] = new RecordedMacro("LeftStickRight",
        [
            new("ButtonDown", "VirtualButtonSouth", 0),
            new("Wait", "", 10),
            new("ButtonUp", "VirtualButtonSouth", 0)
        ]);
        var input = new FakeInput(new NormalizedInputState(true, 0, 1, ControllerButtons.None,
            0.6f, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow));
        var output = new RecordingReportOutput();
        var runtime = new BridgeRuntime(input, output, 0, ProfileCompiler.Compile(profile), profile.ButtonMacros.Values);

        runtime.ProcessOnce();

        Assert.AreEqual(ControllerButtons.South, output.Reports.Single().Buttons & ControllerButtons.South);
    }

    private sealed class FakeInput(NormalizedInputState state) : IInputSource
    {
        public NormalizedInputState State { get; set; } = state;
        public NormalizedInputState Read(uint userIndex) => State;
    }

    private sealed class RecordingOutput : IVirtualControllerOutput
    {
        public int InputUpdates { get; private set; }
        public int Activations { get; private set; }
        public bool Detached { get; private set; }
        public void UpdateInput(NormalizedInputState state) => InputUpdates++;
        public void Activate(MacroActivation activation) => Activations++;
        public void Detach() => Detached = true;
    }

    private sealed class RecordingReportOutput : IVirtualReportOutput
    {
        public List<X360ControllerReport> Reports { get; } = [];
        public void UpdateInput(NormalizedInputState state) => throw new NotSupportedException();
        public void UpdateReport(X360ControllerReport report) => Reports.Add(report);
        public void Activate(MacroActivation activation)
        {
        }
        public void Detach()
        {
        }
    }

    private sealed class Clock : TimeProvider
    {
        public long Elapsed;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Elapsed;
    }
}
