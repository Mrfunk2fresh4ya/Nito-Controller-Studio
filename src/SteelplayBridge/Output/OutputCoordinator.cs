using SteelplayBridge.Profiles;

namespace SteelplayBridge.Output;

public static class OutputCoordinator
{
    private static readonly ControllerButtons[] Sources =
        Enum.GetValues<ControllerButtons>().Where(x => x != ControllerButtons.None).ToArray();

    public static X360ControllerReport BuildReport(
        CompiledProfile profile,
        NormalizedInputState input,
        IReadOnlyCollection<OutputAction> scheduledActions)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(scheduledActions);
        if (!input.IsConnected) return X360ControllerReport.Neutral;

        var buttons = ControllerButtons.None;
        var usingShift = profile.ShiftButton != ControllerButtons.None && input.IsPressed(profile.ShiftButton);
        foreach (var source in Sources)
        {
            if (!input.IsPressed(source)) continue;
            if (usingShift && profile.ShiftMappings.TryGetValue(source, out var shifted))
                buttons |= ToButtons(shifted);
            else if (profile.PrimaryMappings.TryGetValue(source, out var primary))
                buttons |= ToButtons(primary);
        }

        var analog = AnalogMask.None;
        foreach (var action in scheduledActions)
        {
            buttons |= ToButtons(action);
            if (action.Kind == OutputKind.Analog) analog |= (AnalogMask)(1 << (int)action.Analog);
        }

        buttons = ResolveSocd(buttons);

        // A stick direction or trigger that launches a macro no longer drives its own axis (DS4Windows parity:
        // binding either half of an axis neutralizes the whole axis).
        var suppressed = profile.SuppressedAnalogSources;
        bool Suppressed(string a, string b) => suppressed.Contains(a) || suppressed.Contains(b);
        var (leftX, leftY) = profile.LeftStick.Apply(
            Suppressed("LeftStickLeft", "LeftStickRight") ? 0 : input.LeftX,
            Suppressed("LeftStickUp", "LeftStickDown") ? 0 : input.LeftY);
        var (rightX, rightY) = profile.RightStick.Apply(
            Suppressed("RightStickLeft", "RightStickRight") ? 0 : input.RightX,
            Suppressed("RightStickUp", "RightStickDown") ? 0 : input.RightY);
        var leftTrigger = suppressed.Contains("LeftTrigger") ? 0 : profile.LeftTrigger.Apply(input.LeftTrigger);
        var rightTrigger = suppressed.Contains("RightTrigger") ? 0 : profile.RightTrigger.Apply(input.RightTrigger);

        if (analog != AnalogMask.None)
        {
            if (Has(analog, AnalogOutput.LeftTrigger)) leftTrigger = 1;
            if (Has(analog, AnalogOutput.RightTrigger)) rightTrigger = 1;
            leftX = Override(leftX, analog, AnalogOutput.LeftStickLeft, AnalogOutput.LeftStickRight);
            leftY = Override(leftY, analog, AnalogOutput.LeftStickDown, AnalogOutput.LeftStickUp);
            rightX = Override(rightX, analog, AnalogOutput.RightStickLeft, AnalogOutput.RightStickRight);
            rightY = Override(rightY, analog, AnalogOutput.RightStickDown, AnalogOutput.RightStickUp);
        }

        return new(
            buttons,
            ToTrigger(leftTrigger),
            ToTrigger(rightTrigger),
            ToAxis(leftX),
            ToAxis(leftY),
            ToAxis(rightX),
            ToAxis(rightY));
    }

    [Flags]
    private enum AnalogMask { None = 0 }

    private static bool Has(AnalogMask mask, AnalogOutput output) => ((int)mask & (1 << (int)output)) != 0;

    private static float Override(float value, AnalogMask active, AnalogOutput negative, AnalogOutput positive)
    {
        var neg = Has(active, negative);
        var pos = Has(active, positive);
        if (neg == pos) return neg ? 0 : value;
        return pos ? 1 : -1;
    }

    private static ControllerButtons ToButtons(OutputAction action) =>
        action.Kind == OutputKind.VirtualButton ? action.Button : ControllerButtons.None;

    private static ControllerButtons ResolveSocd(ControllerButtons buttons)
    {
        if ((buttons & (ControllerButtons.DPadLeft | ControllerButtons.DPadRight)) == (ControllerButtons.DPadLeft | ControllerButtons.DPadRight))
            buttons &= ~(ControllerButtons.DPadLeft | ControllerButtons.DPadRight);
        if ((buttons & (ControllerButtons.DPadUp | ControllerButtons.DPadDown)) == (ControllerButtons.DPadUp | ControllerButtons.DPadDown))
            buttons &= ~(ControllerButtons.DPadUp | ControllerButtons.DPadDown);
        return buttons;
    }

    private static byte ToTrigger(float value) => (byte)Math.Round(Math.Clamp(value, 0f, 1f) * byte.MaxValue,
        MidpointRounding.AwayFromZero);

    private static short ToAxis(float value)
    {
        var clamped = Math.Clamp(value, -1f, 1f);
        if (clamped <= -1f) return short.MinValue;
        if (clamped >= 1f) return short.MaxValue;
        return (short)Math.Round((double)clamped * short.MaxValue, MidpointRounding.AwayFromZero);
    }
}
