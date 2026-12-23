using Microsoft.VisualStudio.TestTools.UnitTesting;
using SteelplayBridge.Output;

namespace SteelplayBridge.Tests;

[TestClass]
public sealed class RuntimeSupervisorTests
{
    [TestMethod]
    public void StartAttachesVirtualControllerAndSetsRunning()
    {
        var output = new StartableOutput();
        var runtime = new BridgeRuntime(new FakeInput(Connected()), output, 0, []);

        runtime.Start();

        Assert.AreEqual(BridgeRuntimeState.Running, runtime.Status);
        Assert.AreEqual(1, output.AttachCalls);
    }

    [TestMethod]
    public void StartFailsClosedWhenPreflightCannotActivate()
    {
        var output = new StartableOutput(new(false, "blocked", new(false, false)));
        var runtime = new BridgeRuntime(new FakeInput(Connected()), output, 0, []);

        Assert.ThrowsExactly<InvalidOperationException>(() => runtime.Start());

        Assert.AreEqual(BridgeRuntimeState.Faulted, runtime.Status);
        Assert.AreEqual(0, output.AttachCalls);
    }

    [TestMethod]
    public void StopPreventsLaterOutput()
    {
        var output = new StartableOutput();
        var input = new FakeInput(Connected());
        var runtime = new BridgeRuntime(input, output, 0, []);
        runtime.Start();

        runtime.Stop();
        input.State = input.State with { PacketNumber = 2, Buttons = ControllerButtons.South };
        runtime.ProcessOnce();

        Assert.AreEqual(BridgeRuntimeState.Stopped, runtime.Status);
        Assert.AreEqual(0, output.InputUpdates);
        Assert.AreEqual(1, output.DetachCalls);
    }

    private static NormalizedInputState Connected() => new(true, 0, 1, ControllerButtons.None,
        0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow);

    private sealed class FakeInput(NormalizedInputState state) : IInputSource
    {
        public NormalizedInputState State { get; set; } = state;
        public NormalizedInputState Read(uint userIndex) => State;
    }

    private sealed class StartableOutput(VirtualControllerPreflight? preflight = null) : IVirtualController
    {
        public int AttachCalls { get; private set; }
        public int DetachCalls { get; private set; }
        public int InputUpdates { get; private set; }
        public VirtualControllerState State { get; private set; }
        public VirtualControllerPreflight Preflight() => preflight ?? new(true, "ready", new(true, false));
        public void Attach() { AttachCalls++; State = VirtualControllerState.Attached; }
        public void UpdateInput(NormalizedInputState state) => InputUpdates++;
        public void Activate(MacroActivation activation) { }
        public void Detach() { DetachCalls++; State = VirtualControllerState.Detached; }
    }
}
