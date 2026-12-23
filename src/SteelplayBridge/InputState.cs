namespace SteelplayBridge;

[Flags]
public enum ControllerButtons : ushort
{
    None = 0, DPadUp = 0x0001, DPadDown = 0x0002, DPadLeft = 0x0004, DPadRight = 0x0008,
    Start = 0x0010, Back = 0x0020, LeftStick = 0x0040, RightStick = 0x0080,
    LeftShoulder = 0x0100, RightShoulder = 0x0200,
    /// <summary>PS / Xbox guide button (0x0400 is the guide bit in XInput's extended report).</summary>
    Guide = 0x0400,
    /// <summary>DS4 touchpad click (unused XInput bit; stripped for Xbox 360 output).</summary>
    Touchpad = 0x0800,
    South = 0x1000, East = 0x2000, West = 0x4000, North = 0x8000
}

/// <summary>DS4 touchpad contact. Hardware range X 0–1919, Y 0–941 (DS4Windows DS4Touchpad.RESOLUTION_*).</summary>
public readonly record struct TouchPoint(bool Active, ushort X, ushort Y);

/// <summary>Both touchpad contacts; default (no touch) for controllers without a touchpad.</summary>
public readonly record struct TouchpadState(TouchPoint First, TouchPoint Second)
{
    public int Count => (First.Active ? 1 : 0) + (Second.Active ? 1 : 0);
    public bool AnyActive => First.Active || Second.Active;
    /// <summary>The first active contact (the one DS4Windows uses for position-based gestures).</summary>
    public TouchPoint Primary => First.Active ? First : Second;
}

public readonly record struct NormalizedInputState(bool IsConnected, uint UserIndex, uint PacketNumber,
    ControllerButtons Buttons, float LeftX, float LeftY, float RightX, float RightY,
    float LeftTrigger, float RightTrigger, DateTimeOffset Timestamp,
    InputAvailability Availability = InputAvailability.Connected, bool PacketChanged = false,
    long SampleTimestamp = 0, TouchpadState Touch = default)
{
    public bool IsPressed(ControllerButtons button) => (Buttons & button) == button;
}

public enum InputAvailability { Connected, Disconnected, XInputRuntimeUnavailable }
public enum XInputResult { Connected, Disconnected }
public delegate XInputResult XInputRead(uint userIndex, out XInputStateRaw state);

public readonly record struct XInputStateRaw(uint PacketNumber, ushort Buttons, byte LeftTrigger, byte RightTrigger,
    short LeftX, short LeftY, short RightX, short RightY);
