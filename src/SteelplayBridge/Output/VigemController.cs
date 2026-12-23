namespace SteelplayBridge.Output;

using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.DualShock4;

public sealed class VigemController : IVirtualController, IVirtualReportOutput, IDisposable
{
    private readonly IVigemBackend backend;
    private VirtualControllerState state = VirtualControllerState.Detached;
    private X360ControllerReport? lastSubmitted;

    public VigemController() : this(VirtualPadType.DualShock4)
    {
    }

    public VigemController(VirtualPadType padType) : this(new NefariusVigemBackend(padType))
    {
        PadType = padType;
    }

    public VirtualPadType PadType { get; } = VirtualPadType.Xbox360;

    public VigemController(IVigemBackend backend)
    {
        this.backend = backend ?? throw new ArgumentNullException(nameof(backend));
    }

    public VirtualControllerState State => state;

    private VirtualControllerPreflight? cachedPreflight;
    private long cachedPreflightAt;

    /// <summary>
    /// Driver readiness, cached for 2 s: the UI asks every frame, and each real probe opens a new ViGEm connection.
    /// </summary>
    public VirtualControllerPreflight Preflight()
    {
        var now = Environment.TickCount64;
        if (cachedPreflight is { } cached && now - cachedPreflightAt < 2000) return cached;
        cachedPreflight = backend.Preflight();
        cachedPreflightAt = now;
        return cachedPreflight;
    }

    public void Attach()
    {
        if (state == VirtualControllerState.Attached) return;
        if (state == VirtualControllerState.Faulted)
            throw new InvalidOperationException("Virtual controller cleanup must succeed through explicit Detach before attaching again.");

        var preflight = Preflight();
        var supported = PadType == VirtualPadType.DualShock4 ? preflight.Capabilities.SupportsDualShock4 : preflight.Capabilities.SupportsX360;
        if (!preflight.CanActivate || !supported)
            throw new InvalidOperationException($"ViGEm output cannot be activated: {preflight.DiagnosticCode}.");

        try
        {
            backend.Attach();
            lastSubmitted = X360ControllerReport.Neutral;
            state = VirtualControllerState.Attached;
        }
        catch (Exception primary)
        {
            Cleanup(primary);
            throw;
        }
    }

    public void UpdateInput(NormalizedInputState state)
    {
        if (!state.IsConnected)
        {
            Detach();
            return;
        }

        EnsureAttached();
        SubmitOrDetach(Map(state));
    }

    public void UpdateReport(X360ControllerReport report)
    {
        EnsureAttached();
        // The bridge loop runs at ~1 kHz; only changed reports need to cross into the driver.
        if (lastSubmitted == report) return;
        SubmitOrDetach(report);
    }

    public void Activate(MacroActivation activation)
    {
        ArgumentNullException.ThrowIfNull(activation);
        EnsureAttached();
        var primary = new NotSupportedException(
            "Macro output requires an explicit press-duration policy before it can be emitted safely.");
        Cleanup(primary);
        throw primary;
    }

    public void Detach()
    {
        if (state == VirtualControllerState.Detached) return;

        Cleanup();
    }

    public void Dispose() => backend.Dispose();

    private void EnsureAttached()
    {
        if (state != VirtualControllerState.Attached)
            throw new InvalidOperationException("Virtual controller is not attached.");
    }

    private void SubmitOrDetach(X360ControllerReport report)
    {
        try
        {
            backend.Submit(report);
            lastSubmitted = report;
        }
        catch (Exception primary)
        {
            Cleanup(primary);
            throw;
        }
    }

    private void Cleanup(Exception? primary = null)
    {
        lastSubmitted = null;
        var errors = new List<Exception>();
        try
        {
            backend.Submit(X360ControllerReport.Neutral);
        }
        catch (Exception error)
        {
            errors.Add(error);
        }

        try
        {
            backend.Detach();
        }
        catch (Exception error)
        {
            errors.Add(error);
        }
        state = errors.Count == 0 ? VirtualControllerState.Detached : VirtualControllerState.Faulted;
        if (errors.Count == 0) return;
        if (primary is not null) errors.Insert(0, primary);
        if (errors.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        throw new AggregateException("Virtual controller operation and cleanup failures.", errors);
    }

    private static X360ControllerReport Map(NormalizedInputState input) => new(
        input.Buttons,
        ToTrigger(input.LeftTrigger),
        ToTrigger(input.RightTrigger),
        ToAxis(input.LeftX),
        ToAxis(input.LeftY),
        ToAxis(input.RightX),
        ToAxis(input.RightY));

    private static byte ToTrigger(float value) => (byte)Math.Round(Math.Clamp(value, 0f, 1f) * byte.MaxValue,
        MidpointRounding.AwayFromZero);

    private static short ToAxis(float value)
    {
        var clamped = Math.Clamp(value, -1f, 1f);
        if (clamped <= -1f) return short.MinValue;
        if (clamped >= 1f) return short.MaxValue;
        return (short)Math.Round(clamped * short.MaxValue, MidpointRounding.AwayFromZero);
    }

    private sealed class NefariusVigemBackend(VirtualPadType padType) : IVigemBackend
    {
        private ViGEmClient? client;
        private IXbox360Controller? controller;
        private IDualShock4Controller? dualShock;

        public VirtualControllerPreflight Preflight()
        {
            try
            {
                using var probe = new ViGEmClient();
                return new(
                    CanActivate: true,
                    DiagnosticCode: padType == VirtualPadType.DualShock4 ? "vigem-ds4-ready" : "vigem-x360-ready",
                    Capabilities: new VirtualControllerCapabilities(SupportsX360: true, SupportsDualShock4: true));
            }
            catch (Exception error) when (error.GetType().Namespace?.Contains("Nefarius.ViGEm.Client.Exceptions", StringComparison.Ordinal) == true
                || error is DllNotFoundException or BadImageFormatException)
            {
                return new(
                    CanActivate: false,
                    DiagnosticCode: "vigem-client-unavailable: " + error.GetType().Name,
                    Capabilities: new VirtualControllerCapabilities(SupportsX360: false, SupportsDualShock4: false));
            }
        }

        public void Attach()
        {
            client = new ViGEmClient();
            if (padType == VirtualPadType.DualShock4)
            {
                dualShock = client.CreateDualShock4Controller();
                dualShock.AutoSubmitReport = false;
                dualShock.Connect();
            }
            else
            {
                controller = client.CreateXbox360Controller();
                controller.AutoSubmitReport = false;
                controller.Connect();
            }
            Submit(X360ControllerReport.Neutral);
        }

        private static readonly (DualShock4Buttons Bit, DualShock4Button Button)[] Ds4Buttons =
        [
            (DualShock4Buttons.Square, DualShock4Button.Square), (DualShock4Buttons.Cross, DualShock4Button.Cross),
            (DualShock4Buttons.Circle, DualShock4Button.Circle), (DualShock4Buttons.Triangle, DualShock4Button.Triangle),
            (DualShock4Buttons.L1, DualShock4Button.ShoulderLeft), (DualShock4Buttons.R1, DualShock4Button.ShoulderRight),
            (DualShock4Buttons.L2, DualShock4Button.TriggerLeft), (DualShock4Buttons.R2, DualShock4Button.TriggerRight),
            (DualShock4Buttons.Share, DualShock4Button.Share), (DualShock4Buttons.Options, DualShock4Button.Options),
            (DualShock4Buttons.L3, DualShock4Button.ThumbLeft), (DualShock4Buttons.R3, DualShock4Button.ThumbRight)
        ];

        private static readonly DualShock4DPadDirection[] Hats =
        [
            DualShock4DPadDirection.North, DualShock4DPadDirection.Northeast, DualShock4DPadDirection.East, DualShock4DPadDirection.Southeast,
            DualShock4DPadDirection.South, DualShock4DPadDirection.Southwest, DualShock4DPadDirection.West, DualShock4DPadDirection.Northwest,
            DualShock4DPadDirection.None
        ];

        public void Submit(X360ControllerReport report)
        {
            if (dualShock is not null)
            {
                var ds4 = DualShock4Mapping.FromReport(report);
                foreach (var (bit, button) in Ds4Buttons) dualShock.SetButtonState(button, (ds4.Buttons & bit) != 0);
                dualShock.SetDPadDirection(Hats[(int)ds4.Hat]);
                dualShock.SetSpecialButtonsFull((byte)(((ds4.Buttons & DualShock4Buttons.Ps) != 0 ? 1 : 0)
                    | ((ds4.Buttons & DualShock4Buttons.Touchpad) != 0 ? 2 : 0)));
                dualShock.SetAxisValue(DualShock4Axis.LeftThumbX, ds4.LeftX);
                dualShock.SetAxisValue(DualShock4Axis.LeftThumbY, ds4.LeftY);
                dualShock.SetAxisValue(DualShock4Axis.RightThumbX, ds4.RightX);
                dualShock.SetAxisValue(DualShock4Axis.RightThumbY, ds4.RightY);
                dualShock.SetSliderValue(DualShock4Slider.LeftTrigger, ds4.LeftTrigger);
                dualShock.SetSliderValue(DualShock4Slider.RightTrigger, ds4.RightTrigger);
                dualShock.SubmitReport();
                return;
            }
            if (controller is null) throw new InvalidOperationException("ViGEm target is not attached.");
            // Xbox 360 has a guide button but no touchpad: drop the touchpad-click bit.
            controller.SetButtonsFull((ushort)(report.Buttons & ~ControllerButtons.Touchpad));
            controller.LeftTrigger = report.LeftTrigger;
            controller.RightTrigger = report.RightTrigger;
            controller.LeftThumbX = report.LeftThumbX;
            controller.LeftThumbY = report.LeftThumbY;
            controller.RightThumbX = report.RightThumbX;
            controller.RightThumbY = report.RightThumbY;
            controller.SubmitReport();
        }

        public void Detach()
        {
            IVirtualGamepad? target = (IVirtualGamepad?)controller ?? dualShock;
            controller = null;
            dualShock = null;
            try { target?.Disconnect(); }
            finally
            {
                (target as IDisposable)?.Dispose();
                client?.Dispose();
                client = null;
            }
        }

        public void Dispose() => Detach();
    }

    private sealed class UnavailableVigemBackend : IVigemBackend
    {
        private static readonly VirtualControllerPreflight Unavailable = new(
            CanActivate: false,
            DiagnosticCode: "vigem-provider-not-configured",
            Capabilities: new VirtualControllerCapabilities(SupportsX360: false, SupportsDualShock4: false));

        public VirtualControllerPreflight Preflight() => Unavailable;

        public void Attach() => throw new InvalidOperationException("No verified ViGEm provider is configured.");

        public void Submit(X360ControllerReport report) => throw new InvalidOperationException("No verified ViGEm provider is configured.");

        public void Detach()
        {
        }

        public void Dispose()
        {
        }
    }
}
