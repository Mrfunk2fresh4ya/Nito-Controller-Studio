using Microsoft.VisualStudio.TestTools.UnitTesting;
using SteelplayBridge;

namespace SteelplayBridge.Tests;

[TestClass]
public sealed class InputTests
{
    [TestMethod]
    public void EnumerateSlotsIncludesAllFourSlotsAndDoesNotAssumeSlotZero()
    {
        var reader = new XInputReader((uint userIndex, out XInputStateRaw raw) =>
        {
            raw = userIndex == 2
                ? new XInputStateRaw(7, 0, 0, 0, 0, 0, 0, 0)
                : default;
            return userIndex == 2 ? XInputResult.Connected : XInputResult.Disconnected;
        });

        var slots = reader.EnumerateSlots();

        Assert.HasCount(4, slots);
        CollectionAssert.AreEqual(new uint[] { 0, 1, 2, 3 }, slots.Select(slot => slot.UserIndex).ToArray());
        Assert.IsFalse(slots[0].IsConnected);
        Assert.IsTrue(slots[2].IsConnected);
        Assert.AreEqual("xinput-connected", slots[2].DiagnosticCode);
    }

    [TestMethod]
    public void ReadNormalizesRangesAndIdentifiesPacketChanges()
    {
        var samples = new Queue<XInputStateRaw>(new[]
        {
            new XInputStateRaw(10, 0, 0, 255, short.MinValue, short.MaxValue, 0, -16384),
            new XInputStateRaw(10, 0, 0, 255, short.MinValue, short.MaxValue, 0, -16384),
            new XInputStateRaw(11, 0, 0, 255, short.MinValue, short.MaxValue, 0, -16384)
        });
        var reader = new XInputReader((uint _, out XInputStateRaw raw) =>
        {
            raw = samples.Dequeue();
            return XInputResult.Connected;
        });

        var first = reader.Read(1);
        var unchanged = reader.Read(1);
        var changed = reader.Read(1);

        Assert.AreEqual(-1f, first.LeftX);
        Assert.AreEqual(1f, first.LeftY);
        Assert.AreEqual(-0.5f, first.RightY);
        Assert.AreEqual(0f, first.LeftTrigger);
        Assert.AreEqual(1f, first.RightTrigger);
        Assert.IsTrue(first.PacketChanged);
        Assert.IsFalse(unchanged.PacketChanged);
        Assert.IsTrue(changed.PacketChanged);
        Assert.IsGreaterThan(first.SampleTimestamp, changed.SampleTimestamp);
    }

    [TestMethod]
    public void ReadFailsClosedWhenTheXInputRuntimeIsUnavailable()
    {
        var reader = new XInputReader((uint _, out XInputStateRaw raw) =>
        {
            raw = default;
            throw new DllNotFoundException("xinput1_4.dll");
        });

        var state = reader.Read(3);

        Assert.IsFalse(state.IsConnected);
        Assert.AreEqual(InputAvailability.XInputRuntimeUnavailable, state.Availability);
        Assert.AreEqual((uint)3, state.UserIndex);
    }

    [TestMethod]
    public void ReadReportsDisconnectWithoutLeakingStaleInput()
    {
        var reader = new XInputReader((uint _, out XInputStateRaw raw) =>
        {
            raw = new XInputStateRaw(9, (ushort)ControllerButtons.South, 255, 255, 1, 1, 1, 1);
            return XInputResult.Disconnected;
        });

        var state = reader.Read(0);

        Assert.IsFalse(state.IsConnected);
        Assert.AreEqual(InputAvailability.Disconnected, state.Availability);
        Assert.AreEqual(ControllerButtons.None, state.Buttons);
        Assert.AreEqual(0f, state.LeftTrigger);
        Assert.AreEqual(0f, state.RightTrigger);
    }

    [TestMethod]
    public void HidDiscoveryIdentifiesTheKnownSteelplayReceiverWithoutTreatingOtherHidAsVerified()
    {
        var discovery = new HidIdentityDiscovery(() =>
        [
            new HidDeviceRecord("HID\\VID_0C12&PID_0E1A&IG_05", "Steelplay receiver", "OK"),
            new HidDeviceRecord("HID\\VID_045E&PID_028E&IG_00", "Xbox controller", "OK")
        ]);

        var identities = discovery.Discover();

        Assert.HasCount(2, identities);
        Assert.IsTrue(identities[0].IsVerifiedSteelplayReceiver);
        Assert.AreEqual("0C12:0E1A", identities[0].HardwareId);
        Assert.IsFalse(identities[1].IsVerifiedSteelplayReceiver);
    }

    [TestMethod]
    public void DeviceSelectionRejectsAmbiguousAndUnverifiedDevicesBeforeActivation()
    {
        var verifiedA = ControllerIdentity.FromHidRecord(
            new HidDeviceRecord("HID\\VID_0C12&PID_0E1A&IG_01", "Steelplay A", "OK"));
        var verifiedB = ControllerIdentity.FromHidRecord(
            new HidDeviceRecord("HID\\VID_0C12&PID_0E1A&IG_02", "Steelplay B", "OK"));
        var unverified = ControllerIdentity.FromHidRecord(
            new HidDeviceRecord("HID\\VID_045E&PID_028E&IG_00", "Xbox", "OK"));

        var ambiguous = ControllerIdentitySelector.Select([verifiedA, verifiedB], requestedStableId: null);
        var unverifiedSelection = ControllerIdentitySelector.Select([unverified], unverified.StableId);
        var explicitSelection = ControllerIdentitySelector.Select([verifiedA, verifiedB], verifiedB.StableId);

        Assert.IsFalse(ambiguous.CanActivate);
        Assert.AreEqual("multiple-verified-devices-require-explicit-selection", ambiguous.DiagnosticCode);
        Assert.IsFalse(unverifiedSelection.CanActivate);
        Assert.AreEqual("selected-device-is-not-a-verified-steelplay-receiver", unverifiedSelection.DiagnosticCode);
        Assert.IsFalse(explicitSelection.CanActivate);
        Assert.AreEqual("live-slot-correlation-required", explicitSelection.DiagnosticCode);
        Assert.AreEqual(verifiedB.StableId, explicitSelection.SelectedDevice!.StableId);
    }
}
