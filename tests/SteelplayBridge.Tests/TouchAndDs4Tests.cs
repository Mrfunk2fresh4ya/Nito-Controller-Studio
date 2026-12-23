using Microsoft.VisualStudio.TestTools.UnitTesting;
using SteelplayBridge.Output;
using SteelplayBridge.Profiles;

namespace SteelplayBridge.Tests;

[TestClass]
public sealed class TouchAndDs4Tests
{
    private static TouchpadState One(int x, int y) => new(new(true, (ushort)x, (ushort)y), default);
    private static TouchpadState Two(int x) => new(new(true, (ushort)x, 400), new(true, 1500, 400));
    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    [TestMethod]
    public void ReleaseModeFiresRegionWhenFingerLifts()
    {
        var tracker = new TouchGestureTracker { Mode = TouchButtonMode.Release };

        Assert.AreEqual(TouchGestures.None, tracker.Update(One(300, 400), false, Ms(0)));
        Assert.AreEqual(TouchGestures.TouchLeft, tracker.Update(default, false, Ms(8)));
        Assert.AreEqual(TouchGestures.TouchLeft, tracker.Update(default, false, Ms(40)), "held briefly so a 60 Hz game sees it");
        Assert.AreEqual(TouchGestures.None, tracker.Update(default, false, Ms(60)));

        tracker.Update(One(1700, 400), false, Ms(100));
        Assert.AreEqual(TouchGestures.TouchRight, tracker.Update(default, false, Ms(108)));
        tracker.Update(Two(300), false, Ms(200));
        Assert.AreEqual(TouchGestures.TouchMulti, tracker.Update(default, false, Ms(208)));
    }

    [TestMethod]
    public void SplitIsAtTwoFifthsOfThePadLikeDs4Windows()
    {
        var tracker = new TouchGestureTracker { Mode = TouchButtonMode.Touch };
        Assert.AreEqual(TouchGestures.TouchLeft, tracker.Update(One(TouchGestureTracker.SplitX - 1, 100), false, Ms(0)));
        tracker.Reset();
        Assert.AreEqual(TouchGestures.TouchRight, tracker.Update(One(TouchGestureTracker.SplitX, 100), false, Ms(10)));
    }

    [TestMethod]
    public void SwipesNeedThreeHundredUnitsAndDoNotAlsoFireARegion()
    {
        var tracker = new TouchGestureTracker { Mode = TouchButtonMode.Release };
        tracker.Update(One(1000, 400), false, Ms(0));
        Assert.AreEqual(TouchGestures.None, tracker.Update(One(1250, 400), false, Ms(8)));
        Assert.AreEqual(TouchGestures.SwipeRight, tracker.Update(One(1320, 400), false, Ms(16)));
        Assert.AreEqual(TouchGestures.SwipeRight, tracker.Update(One(1600, 400), false, Ms(24)), "latched for the touch");
        Assert.AreEqual(TouchGestures.None, tracker.Update(default, false, Ms(32)), "no region after a swipe");

        tracker.Update(One(900, 800), false, Ms(100));
        Assert.AreEqual(TouchGestures.SwipeUp | TouchGestures.SwipeLeft, tracker.Update(One(500, 400), false, Ms(108)));
    }

    [TestMethod]
    public void ClickModeHoldsRegionWhileClickedAndUpperWithoutFinger()
    {
        var tracker = new TouchGestureTracker { Mode = TouchButtonMode.Click };
        Assert.AreEqual(TouchGestures.None, tracker.Update(One(300, 400), false, Ms(0)));
        Assert.AreEqual(TouchGestures.TouchLeft, tracker.Update(One(300, 400), true, Ms(8)));
        Assert.AreEqual(TouchGestures.None, tracker.Update(One(300, 400), false, Ms(16)));
        Assert.AreEqual(TouchGestures.TouchUpper, tracker.Update(default, true, Ms(30)));
    }

    [TestMethod]
    public void ParsesUsbReportButtonsSticksTriggersAndTouch()
    {
        var r = new byte[64];
        r[0] = 0x01; r[1] = 0; r[2] = 255; r[3] = 128; r[4] = 128;
        r[5] = 0x20 | 0x10 | 6;          // Cross + Square, D-pad left
        r[6] = 0x80 | 0x01;              // R3 + L1
        r[7] = 0x01 | 0x02;              // PS + touchpad click
        r[8] = 200; r[9] = 0;
        // touch 1 active at x=1000 (0x3E8), y=500 (0x1F4); touch 2 inactive
        r[35] = 0x05; r[36] = 0xE8; r[37] = 0x43; r[38] = 0x1F; r[39] = 0x80;

        Assert.IsTrue(Ds4Report.TryParse(r, out var s));

        Assert.AreEqual(ControllerButtons.South | ControllerButtons.West | ControllerButtons.DPadLeft | ControllerButtons.RightStick
            | ControllerButtons.LeftShoulder | ControllerButtons.Guide | ControllerButtons.Touchpad, s.Buttons);
        Assert.AreEqual(-1f, s.LeftX, 0.01f);
        Assert.AreEqual(-1f, s.LeftY, 0.01f, "DS4 Y=255 is down, which is -1 in XInput orientation");
        Assert.AreEqual(0f, s.RightX, 0.01f);
        Assert.AreEqual(200 / 255f, s.LeftTrigger, 0.001f);
        Assert.IsTrue(s.Touch.First.Active);
        Assert.AreEqual(1000, s.Touch.First.X);
        Assert.AreEqual(500, s.Touch.First.Y);
        Assert.IsFalse(s.Touch.Second.Active);
    }

    [TestMethod]
    public void ParsesBluetoothReportTwoBytesFurther()
    {
        var r = new byte[78];
        r[0] = 0x11; r[3] = 128; r[4] = 128; r[5] = 128; r[6] = 128; r[7] = 0x40 | 8; r[8] = 0x02;

        Assert.IsTrue(Ds4Report.TryParse(r, out var s));
        Assert.AreEqual(ControllerButtons.East | ControllerButtons.RightShoulder, s.Buttons);
        Assert.IsFalse(Ds4Report.TryParse(new byte[] { 0x05, 1, 2 }, out _));
    }

    [TestMethod]
    public void RuntimePlaysTouchpadMacroAndPassesPsAndTouchClickThrough()
    {
        var clock = new Clock();
        var bridge = BridgeProfile.CreateDefault();
        bridge.ButtonMacros["TouchLeft"] = new RecordedMacro("TouchLeft",
            [new("ButtonDown", "VirtualButtonNorth", 0), new("Wait", "", 30), new("ButtonUp", "VirtualButtonNorth", 0)]);
        var input = new Input(new(true, 0, 1, ControllerButtons.Guide, 0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow, Touch: One(200, 300)));
        var output = new Output();
        var runtime = new BridgeRuntime(input, output, 0, ProfileCompiler.Compile(bridge), bridge.ButtonMacros.Values, timeProvider: clock);

        runtime.ProcessOnce();
        Assert.AreEqual(ControllerButtons.Guide, output.Last.Buttons & ControllerButtons.Guide, "PS passes through");
        input.State = input.State with { Touch = default, Buttons = ControllerButtons.Touchpad };
        clock.Elapsed = 5; runtime.ProcessOnce();

        Assert.AreEqual(ControllerButtons.North, output.Last.Buttons & ControllerButtons.North, "finger lifted on the left plays the macro");
        Assert.AreEqual(ControllerButtons.Touchpad, output.Last.Buttons & ControllerButtons.Touchpad);
        var ds4 = DualShock4Mapping.FromReport(output.Last);
        Assert.AreEqual(DualShock4Buttons.Touchpad | DualShock4Buttons.Triangle, ds4.Buttons);
    }

    [TestMethod]
    public void AutoFollowsTheControllerYouUseAndIgnoresAnIdleOne()
    {
        static NormalizedInputState Pad(ControllerButtons b = ControllerButtons.None, float rx = 0) =>
            new(true, 0, 1, b, 0, 0, rx, 0, 0, 0, DateTimeOffset.UtcNow);
        var wiredDs4 = new Input(Pad());
        var wireless = new Input(Pad());
        var source = new PreferredInputSource(wiredDs4, wireless);

        Assert.IsFalse(source.UsingDs4 && source.Read(0).IsConnected, "both idle: wireless (XInput) is preferred");
        source.Read(0);
        Assert.IsFalse(source.UsingDs4);

        wireless.State = Pad(rx: -1);                 // push right stick left on the wireless pad
        Assert.AreEqual(-1f, source.Read(0).RightX);
        wireless.State = Pad();
        source.Read(0);
        Assert.IsFalse(source.UsingDs4, "the idle wired DS4 never steals input");

        wiredDs4.State = Pad(ControllerButtons.South); // now use the wired DS4
        Assert.AreEqual(ControllerButtons.South, source.Read(0).Buttons);
        Assert.IsTrue(source.UsingDs4);
        wiredDs4.State = Pad();
        source.Read(0);
        Assert.IsTrue(source.UsingDs4, "stays on the last used controller");

        wiredDs4.State = default;                     // wired DS4 unplugged
        source.Read(0);
        Assert.IsFalse(source.UsingDs4);

        source.Preference = InputPreference.Ds4;
        wiredDs4.State = Pad(); wireless.State = Pad(ControllerButtons.North);
        Assert.AreEqual(ControllerButtons.None, source.Read(0).Buttons, "locked to the DS4");
    }

    [TestMethod]
    public void AutoFollowsASecondXInputPadOnAnotherSlot()
    {
        var slots = new SlotInput();
        slots.States[0] = new(true, 0, 1, ControllerButtons.None, 0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow); // Steelplay
        slots.States[1] = new(true, 1, 1, ControllerButtons.None, 0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow); // Q300
        var source = new PreferredInputSource(new Input(default), slots);

        source.Read(0);
        Assert.AreEqual(0u, source.ActiveSlot, "idle: stays on the selected slot");
        slots.States[1] = slots.States[1] with { Buttons = ControllerButtons.West };
        var s = source.Read(0);
        Assert.AreEqual(ControllerButtons.West, s.Buttons);
        Assert.AreEqual(1u, source.ActiveSlot);
        Assert.AreEqual(0u, s.UserIndex, "reported as the selected slot");
        slots.States[1] = slots.States[1] with { Buttons = ControllerButtons.None };
        slots.States[0] = slots.States[0] with { Buttons = ControllerButtons.South };
        Assert.AreEqual(ControllerButtons.South, source.Read(0).Buttons);
        Assert.AreEqual(0u, source.ActiveSlot);

        source.Preference = InputPreference.XInput;
        slots.States[1] = slots.States[1] with { Buttons = ControllerButtons.North };
        slots.States[0] = slots.States[0] with { Buttons = ControllerButtons.None };
        Assert.AreEqual(ControllerButtons.None, source.Read(0).Buttons, "XInput mode = selected slot only");
    }

    private sealed class SlotInput : IInputSource
    {
        public NormalizedInputState[] States { get; } = new NormalizedInputState[4];
        public NormalizedInputState Read(uint userIndex) => States[userIndex];
    }

    private sealed class Input(NormalizedInputState state) : IInputSource
    {
        public NormalizedInputState State { get; set; } = state;
        public NormalizedInputState Read(uint userIndex) => State with { UserIndex = userIndex };
    }

    private sealed class Output : IVirtualReportOutput
    {
        public X360ControllerReport Last { get; private set; }
        public void UpdateInput(NormalizedInputState state) => throw new NotSupportedException();
        public void UpdateReport(X360ControllerReport report) => Last = report;
        public void Activate(MacroActivation activation) { }
        public void Detach() { }
    }

    private sealed class Clock : TimeProvider
    {
        public long Elapsed;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Elapsed;
    }
}
