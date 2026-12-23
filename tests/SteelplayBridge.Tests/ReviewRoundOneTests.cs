using Microsoft.VisualStudio.TestTools.UnitTesting;
using SteelplayBridge.Output;
using System.Text.Json;

namespace SteelplayBridge.Tests;

[TestClass]
public sealed class ReviewRoundOneTests
{
    private static MacroEngine Engine() => new(
        [new("M1", [new(0x4000), new(0x3000)], "VirtualButtonA")], TimeSpan.FromMilliseconds(100));

    [TestMethod]
    public void LaterChordAllowsPartialPressReleaseAndRepress()
    {
        ushort[][] cases = [[0x4000, 0, 0x1000, 0x3000], [0x4000, 0, 0x1000, 0, 0x1000, 0x3000]];
        foreach (var samples in cases)
        {
            var engine = Engine();
            for (int i = 0; i < samples.Length; i++)
                Assert.HasCount(i == samples.Length - 1 ? 1 : 0, engine.Observe(samples[i], TimeSpan.FromMilliseconds(i)));
            Assert.HasCount(0, engine.Observe(0x3000, TimeSpan.FromMilliseconds(10)));
            engine.Observe(0, TimeSpan.FromMilliseconds(11));
            Assert.HasCount(0, engine.Observe(0x3000, TimeSpan.FromMilliseconds(12)));
        }
    }

    [TestMethod]
    public void UnrelatedPressStillCancelsPendingChord()
    {
        var engine = Engine();
        ushort[] samples = [0x4000, 0, 0x1000, 0x9000, 0, 0x3000];
        for (int i = 0; i < samples.Length; i++)
            Assert.HasCount(0, engine.Observe(samples[i], TimeSpan.FromMilliseconds(i)));
    }

    [TestMethod]
    public void PartialPressDoesNotExtendStepDeadline()
    {
        var engine = Engine();
        engine.Observe(0x4000, TimeSpan.Zero);
        engine.Observe(0, TimeSpan.FromMilliseconds(1));
        engine.Observe(0x1000, TimeSpan.FromMilliseconds(99));
        Assert.HasCount(0, engine.Observe(0x3000, TimeSpan.FromMilliseconds(101)));
    }

    [TestMethod]
    public void SaveRejectsMalformedDestinationAndPreservesValidBackup()
        => AssertRejectedDestination("{ malformed", malformed: true);

    [TestMethod]
    public void SaveRejectsInvalidDestinationAndPreservesValidBackup()
        => AssertRejectedDestination("{\"SequenceTimeoutMs\":0}", malformed: false);

    private static void AssertRejectedDestination(string contents, bool malformed)
    {
        var path = Path.Combine(Path.GetTempPath(), $"steelplay-review-{Guid.NewGuid():N}.json");
        try
        {
            ProfileStore.Save(path + ".bak", BridgeProfile.CreateDefault());
            var backup = File.ReadAllBytes(path + ".bak");
            File.WriteAllText(path, contents);
            var original = File.ReadAllBytes(path);
            for (int i = 0; i < 2; i++)
            {
                if (malformed) Assert.Throws<JsonException>(() => ProfileStore.Save(path, BridgeProfile.CreateDefault()));
                else Assert.ThrowsExactly<InvalidDataException>(() => ProfileStore.Save(path, BridgeProfile.CreateDefault()));
                CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
                CollectionAssert.AreEqual(backup, File.ReadAllBytes(path + ".bak"));
            }
        }
        finally { File.Delete(path); File.Delete(path + ".bak"); }
    }

    [TestMethod]
    public void FaultedOwnershipBlocksAttachUntilExplicitCleanupSucceeds()
    {
        var backend = new RecoverableBackend();
        var controller = new VigemController(backend);
        controller.Attach();
        Assert.ThrowsExactly<IOException>(controller.Detach);
        Assert.AreEqual(VirtualControllerState.Faulted, controller.State);
        Assert.ThrowsExactly<InvalidOperationException>(controller.Attach);
        Assert.AreEqual(1, backend.AttachCalls);
        backend.FailDetach = false;
        Assert.ThrowsExactly<InvalidOperationException>(controller.Attach);
        Assert.AreEqual(1, backend.AttachCalls);
        controller.Detach();
        Assert.AreEqual(VirtualControllerState.Detached, controller.State);
        controller.Attach();
        Assert.AreEqual(2, backend.AttachCalls);
        Assert.AreEqual(VirtualControllerState.Attached, controller.State);
    }

    private sealed class RecoverableBackend : IVigemBackend
    {
        public bool FailDetach = true;
        public int AttachCalls;
        public VirtualControllerPreflight Preflight() => new(true, "test", new(true, false));
        public void Attach() => AttachCalls++;
        public void Submit(X360ControllerReport report) { }
        public void Detach() { if (FailDetach) throw new IOException("ownership unknown"); }
        public void Dispose()
        {
        }
    }
}
