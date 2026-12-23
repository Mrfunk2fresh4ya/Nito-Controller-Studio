using System.Runtime.InteropServices;

namespace SteelplayBridge;

internal static class XInputNative
{
    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern uint GetState(uint userIndex, out NativeState state);

    // Ordinal 100 is XInputGetStateEx: identical layout, but it also reports the guide/PS button (0x0400),
    // which the documented XInputGetState always masks out.
    [DllImport("xinput1_4.dll", EntryPoint = "#100")]
    private static extern uint GetStateEx(uint userIndex, out NativeState state);

    private static bool extendedUnavailable;

    internal static XInputResult Read(uint userIndex, out XInputStateRaw state)
    {
        NativeState native;
        uint result;
        if (!extendedUnavailable)
        {
            try { result = GetStateEx(userIndex, out native); }
            catch (EntryPointNotFoundException) { extendedUnavailable = true; result = GetState(userIndex, out native); }
        }
        else result = GetState(userIndex, out native);
        state = new XInputStateRaw(native.PacketNumber, native.Gamepad.Buttons, native.Gamepad.LeftTrigger,
            native.Gamepad.RightTrigger, native.Gamepad.LeftX, native.Gamepad.LeftY,
            native.Gamepad.RightX, native.Gamepad.RightY);
        return result == 0 ? XInputResult.Connected : XInputResult.Disconnected;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeState
    {
        public uint PacketNumber;
        public NativeGamepad Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeGamepad
    {
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short LeftX;
        public short LeftY;
        public short RightX;
        public short RightY;
    }
}
