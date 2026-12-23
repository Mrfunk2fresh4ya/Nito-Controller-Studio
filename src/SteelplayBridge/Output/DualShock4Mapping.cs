namespace SteelplayBridge.Output;

/// <summary>Which virtual controller ViGEm presents to games.</summary>
public enum VirtualPadType
{
    /// <summary>Sony DualShock 4 — what DS4Windows outputs (OutputContDevice=DS4).</summary>
    DualShock4,
    /// <summary>Microsoft Xbox 360 (XUSB). Games that read Raw Input/DirectInput see both triggers on one shared axis.</summary>
    Xbox360
}

[Flags]
public enum DualShock4Buttons : ushort
{
    None = 0, Square = 1 << 0, Cross = 1 << 1, Circle = 1 << 2, Triangle = 1 << 3,
    L1 = 1 << 4, R1 = 1 << 5, L2 = 1 << 6, R2 = 1 << 7, Share = 1 << 8, Options = 1 << 9, L3 = 1 << 10, R3 = 1 << 11, Ps = 1 << 12,
    Touchpad = 1 << 13
}

public enum DualShock4Hat { North, NorthEast, East, SouthEast, South, SouthWest, West, NorthWest, None }

/// <summary>A DualShock 4 report. Stick bytes: 128 centre, X grows right, Y grows DOWN (0 = up), unlike XInput.</summary>
public readonly record struct DualShock4Report(DualShock4Buttons Buttons, DualShock4Hat Hat,
    byte LeftX, byte LeftY, byte RightX, byte RightY, byte LeftTrigger, byte RightTrigger)
{
    public static DualShock4Report Neutral { get; } = new(DualShock4Buttons.None, DualShock4Hat.None, 128, 128, 128, 128, 0, 0);
}

public static class DualShock4Mapping
{
    /// <summary>Maps the controller-neutral report to DualShock 4 layout (A→Cross, B→Circle, X→Square, Y→Triangle).</summary>
    public static DualShock4Report FromReport(X360ControllerReport report)
    {
        var b = report.Buttons;
        var buttons = DualShock4Buttons.None;
        void Map(ControllerButtons source, DualShock4Buttons target) { if ((b & source) != 0) buttons |= target; }
        Map(ControllerButtons.South, DualShock4Buttons.Cross);
        Map(ControllerButtons.East, DualShock4Buttons.Circle);
        Map(ControllerButtons.West, DualShock4Buttons.Square);
        Map(ControllerButtons.North, DualShock4Buttons.Triangle);
        Map(ControllerButtons.LeftShoulder, DualShock4Buttons.L1);
        Map(ControllerButtons.RightShoulder, DualShock4Buttons.R1);
        Map(ControllerButtons.LeftStick, DualShock4Buttons.L3);
        Map(ControllerButtons.RightStick, DualShock4Buttons.R3);
        Map(ControllerButtons.Start, DualShock4Buttons.Options);
        Map(ControllerButtons.Back, DualShock4Buttons.Share);
        Map(ControllerButtons.Guide, DualShock4Buttons.Ps);
        Map(ControllerButtons.Touchpad, DualShock4Buttons.Touchpad);
        // A real DS4 sets the L2/R2 digital bits whenever the trigger is off its rest position.
        if (report.LeftTrigger > 0) buttons |= DualShock4Buttons.L2;
        if (report.RightTrigger > 0) buttons |= DualShock4Buttons.R2;

        return new(buttons, ToHat(b),
            ToByte(report.LeftThumbX), InvertedByte(report.LeftThumbY),
            ToByte(report.RightThumbX), InvertedByte(report.RightThumbY),
            report.LeftTrigger, report.RightTrigger);
    }

    private static DualShock4Hat ToHat(ControllerButtons b)
    {
        var up = (b & ControllerButtons.DPadUp) != 0;
        var down = (b & ControllerButtons.DPadDown) != 0;
        var left = (b & ControllerButtons.DPadLeft) != 0;
        var right = (b & ControllerButtons.DPadRight) != 0;
        if (up && down) up = down = false;
        if (left && right) left = right = false;
        return (up, down, left, right) switch
        {
            (true, _, false, true) => DualShock4Hat.NorthEast,
            (true, _, true, false) => DualShock4Hat.NorthWest,
            (true, _, _, _) => DualShock4Hat.North,
            (_, true, false, true) => DualShock4Hat.SouthEast,
            (_, true, true, false) => DualShock4Hat.SouthWest,
            (_, true, _, _) => DualShock4Hat.South,
            (_, _, true, _) => DualShock4Hat.West,
            (_, _, _, true) => DualShock4Hat.East,
            _ => DualShock4Hat.None
        };
    }

    // -32768..32767 → 0..255 with 0 → 128.
    private static byte ToByte(short value) => (byte)((value + 32768) >> 8);

    // Centre must stay exactly 128 on the inverted axis too, or games read a constant drift.
    private static byte InvertedByte(short value) => value == 0 ? (byte)128 : (byte)(255 - ToByte(value));
}
