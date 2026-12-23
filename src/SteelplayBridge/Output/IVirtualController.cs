namespace SteelplayBridge.Output;

public interface IVirtualController : IVirtualControllerOutput
{
    VirtualControllerPreflight Preflight();
    VirtualControllerState State { get; }
    void Attach();
}

public interface IVigemBackend : IDisposable
{
    VirtualControllerPreflight Preflight();
    void Attach();
    void Submit(X360ControllerReport report);
    void Detach();
}

public sealed record VirtualControllerCapabilities(bool SupportsX360, bool SupportsDualShock4);

public sealed record VirtualControllerPreflight(
    bool CanActivate,
    string DiagnosticCode,
    VirtualControllerCapabilities Capabilities);

public readonly record struct X360ControllerReport(
    ControllerButtons Buttons,
    byte LeftTrigger,
    byte RightTrigger,
    short LeftThumbX,
    short LeftThumbY,
    short RightThumbX,
    short RightThumbY)
{
    public static X360ControllerReport Neutral { get; } = new(ControllerButtons.None, 0, 0, 0, 0, 0, 0);
}
