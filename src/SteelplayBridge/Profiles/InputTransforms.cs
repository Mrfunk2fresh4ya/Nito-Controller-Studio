namespace SteelplayBridge.Profiles;

public sealed class StickTransform
{
    public float DeadZone { get; set; }
    public float AntiDeadZone { get; set; }
    public float Curve { get; set; } = 1f;
    public float Sensitivity { get; set; } = 1f;
    public float RotationDegrees { get; set; }
    public bool InvertX { get; set; }
    public bool InvertY { get; set; }

    public (float X, float Y) Apply(float x, float y)
    {
        Validate();
        x = Math.Clamp(x, -1f, 1f);
        y = Math.Clamp(y, -1f, 1f);
        var magnitude = MathF.Sqrt(x * x + y * y);
        if (magnitude <= DeadZone) return (0f, 0f);
        var directionX = x / magnitude;
        var directionY = y / magnitude;
        var normalized = Math.Clamp((magnitude - DeadZone) / Math.Max(0.0001f, 1f - DeadZone), 0f, 1f);
        var curved = MathF.Pow(normalized, Curve);
        var scaled = Math.Clamp(AntiDeadZone + (1f - AntiDeadZone) * curved, 0f, 1f) * Sensitivity;
        var outX = directionX * scaled;
        var outY = directionY * scaled;
        var radians = RotationDegrees * MathF.PI / 180f;
        var rotatedX = outX * MathF.Cos(radians) - outY * MathF.Sin(radians);
        var rotatedY = outX * MathF.Sin(radians) + outY * MathF.Cos(radians);
        if (InvertX) rotatedX = -rotatedX;
        if (InvertY) rotatedY = -rotatedY;
        return (Snap(Math.Clamp(rotatedX, -1f, 1f)), Snap(Math.Clamp(rotatedY, -1f, 1f)));
    }

    private static float Snap(float value)
    {
        var rounded = MathF.Round(value, 6, MidpointRounding.AwayFromZero);
        return MathF.Abs(rounded) < 0.000001f ? 0f : rounded;
    }

    private void Validate()
    {
        if (!float.IsFinite(DeadZone) || DeadZone is < 0f or >= 1f) throw new InvalidDataException("Stick dead zone must be 0 inclusive and below 1.");
        if (!float.IsFinite(AntiDeadZone) || AntiDeadZone is < 0f or > 1f) throw new InvalidDataException("Stick anti-dead zone must be between 0 and 1.");
        if (!float.IsFinite(Curve) || Curve is < 0.2f or > 5f) throw new InvalidDataException("Stick curve must be between 0.2 and 5.");
        if (!float.IsFinite(Sensitivity) || Sensitivity is < 0f or > 3f) throw new InvalidDataException("Stick sensitivity must be between 0 and 3.");
        if (!float.IsFinite(RotationDegrees) || RotationDegrees is < -180f or > 180f) throw new InvalidDataException("Stick rotation must be between -180 and 180 degrees.");
    }
}

public sealed class TriggerTransform
{
    public float DeadZone { get; set; }
    public float AntiDeadZone { get; set; }
    public float Curve { get; set; } = 1f;
    public float Sensitivity { get; set; } = 1f;

    public float Apply(float value)
    {
        Validate();
        value = Math.Clamp(value, 0f, 1f);
        if (value <= DeadZone) return 0f;
        var normalized = Math.Clamp((value - DeadZone) / Math.Max(0.0001f, 1f - DeadZone), 0f, 1f);
        var curved = MathF.Pow(normalized, Curve);
        return Math.Clamp((AntiDeadZone + (1f - AntiDeadZone) * curved) * Sensitivity, 0f, 1f);
    }

    private void Validate()
    {
        if (!float.IsFinite(DeadZone) || DeadZone is < 0f or >= 1f) throw new InvalidDataException("Trigger dead zone must be 0 inclusive and below 1.");
        if (!float.IsFinite(AntiDeadZone) || AntiDeadZone is < 0f or > 1f) throw new InvalidDataException("Trigger anti-dead zone must be between 0 and 1.");
        if (!float.IsFinite(Curve) || Curve is < 0.2f or > 5f) throw new InvalidDataException("Trigger curve must be between 0.2 and 5.");
        if (!float.IsFinite(Sensitivity) || Sensitivity is < 0f or > 3f) throw new InvalidDataException("Trigger sensitivity must be between 0 and 3.");
    }
}
