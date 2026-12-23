using Microsoft.VisualStudio.TestTools.UnitTesting;
using SteelplayBridge;
using SteelplayBridge.Output;

namespace SteelplayBridge.Tests;

[TestClass]
public sealed class OutputTests
{
    [TestMethod]
    public void UnavailableOutputProviderCannotActivateVirtualController()
    {
        var controller = new VigemController(new RecordingBackend(new(
            CanActivate: false,
            DiagnosticCode: "vigem-provider-not-configured",
            Capabilities: new VirtualControllerCapabilities(SupportsX360: false, SupportsDualShock4: false))));
        var preflight = controller.Preflight();

        Assert.IsFalse(preflight.CanActivate);
        Assert.AreEqual("vigem-provider-not-configured", preflight.DiagnosticCode);
        Assert.ThrowsExactly<InvalidOperationException>(() => controller.Attach());
    }

    [TestMethod]
    public void AttachedControllerMapsNormalizedInputToX360Report()
    {
        var backend = new RecordingBackend(AvailablePreflight);
        var controller = new VigemController(backend);
        var input = new NormalizedInputState(true, 0, 4, ControllerButtons.South | ControllerButtons.RightShoulder,
            -1f, 1f, 0.5f, -0.5f, 0.25f, 0.75f, DateTimeOffset.UtcNow);

        controller.Attach();
        controller.UpdateInput(input);

        Assert.AreEqual(VirtualControllerState.Attached, controller.State);
        Assert.AreEqual(new X360ControllerReport(ControllerButtons.South | ControllerButtons.RightShoulder,
            64, 191, short.MinValue, short.MaxValue, 16384, -16384), backend.Reports.Single());
    }

    [TestMethod]
    public void DetachSendsNeutralReportBeforeDetachingAndIsIdempotent()
    {
        var backend = new RecordingBackend(AvailablePreflight);
        var controller = new VigemController(backend);

        controller.Attach();
        controller.UpdateInput(ConnectedInput(ControllerButtons.South));
        controller.Detach();
        controller.Detach();

        CollectionAssert.AreEqual(new[]
        {
            new X360ControllerReport(ControllerButtons.South, 0, 0, 0, 0, 0, 0),
            X360ControllerReport.Neutral
        }, backend.Reports);
        Assert.AreEqual(1, backend.DetachCalls);
        Assert.AreEqual(VirtualControllerState.Detached, controller.State);
    }

    [TestMethod]
    public void AttachFailureDetachesProviderAndLeavesControllerDetached()
    {
        var backend = new RecordingBackend(AvailablePreflight) { AttachException = new InvalidOperationException("bus rejected target") };
        var controller = new VigemController(backend);

        Assert.ThrowsExactly<InvalidOperationException>(() => controller.Attach());

        Assert.AreEqual(1, backend.DetachCalls);
        Assert.AreEqual(VirtualControllerState.Detached, controller.State);
    }

    [TestMethod]
    public void SubmitFailureNeutralizesAndDetachesController()
    {
        var backend = new RecordingBackend(AvailablePreflight) { FailFirstSubmit = true };
        var controller = new VigemController(backend);

        controller.Attach();
        Assert.ThrowsExactly<InvalidOperationException>(() => controller.UpdateInput(ConnectedInput(ControllerButtons.South)));

        CollectionAssert.AreEqual(new[] { X360ControllerReport.Neutral }, backend.Reports);
        Assert.AreEqual(1, backend.DetachCalls);
        Assert.AreEqual(VirtualControllerState.Detached, controller.State);
    }

    [TestMethod]
    public void UnsupportedMacroActivationNeutralizesAndDetachesController()
    {
        var backend = new RecordingBackend(AvailablePreflight);
        var controller = new VigemController(backend);

        controller.Attach();
        Assert.ThrowsExactly<NotSupportedException>(() => controller.Activate(
            new MacroActivation("M2", "VirtualButtonA", DateTimeOffset.UtcNow)));

        CollectionAssert.AreEqual(new[] { X360ControllerReport.Neutral }, backend.Reports);
        Assert.AreEqual(1, backend.DetachCalls);
        Assert.AreEqual(VirtualControllerState.Detached, controller.State);
    }

    private static readonly VirtualControllerPreflight AvailablePreflight = new(
        CanActivate: true,
        DiagnosticCode: "vigem-x360-ready",
        Capabilities: new VirtualControllerCapabilities(SupportsX360: true, SupportsDualShock4: false));

    private static NormalizedInputState ConnectedInput(ControllerButtons buttons) => new(true, 0, 1, buttons,
        0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow);

    private sealed class RecordingBackend(VirtualControllerPreflight preflight) : IVigemBackend
    {
        public List<X360ControllerReport> Reports { get; } = [];
        public Exception? AttachException { get; init; }
        public bool FailFirstSubmit { get; init; }
        public int DetachCalls { get; private set; }
        private bool hasFailedSubmit;

        public VirtualControllerPreflight Preflight() => preflight;

        public void Attach()
        {
            if (AttachException is not null) throw AttachException;
        }

        public void Submit(X360ControllerReport report)
        {
            if (FailFirstSubmit && !hasFailedSubmit)
            {
                hasFailedSubmit = true;
                throw new InvalidOperationException("report failed");
            }

            Reports.Add(report);
        }

        public void Detach() => DetachCalls++;
        public void Dispose()
        {
        }
    }
}
