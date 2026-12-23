using Microsoft.VisualStudio.TestTools.UnitTesting;
using SteelplayBridge.Capture;

namespace SteelplayBridge.Tests;

[TestClass]
public sealed class CaptureTests
{
    [TestMethod]
    public async Task DisconnectSavesRecordingAndDoesNotRestartOnReconnect()
    {
        var root = Path.Combine(Path.GetTempPath(), "capture-" + Guid.NewGuid().ToString("N"));
        try
        {
            var input = new FakeInput();
            await using var monitor = new CaptureMonitor(input, root);
            Assert.ThrowsExactly<InvalidOperationException>(() => monitor.StartRecording("No input"));
            monitor.PollOnce();
            monitor.StartRecording("Disconnect");
            Assert.ThrowsExactly<InvalidOperationException>(() => monitor.SelectSlot(1));
            monitor.Mark("M2");
            input.Connected = false;
            monitor.PollOnce();
            Assert.IsFalse(monitor.Snapshot.Recording);
            var session = CaptureStore.Load(monitor.Snapshot.SavedPath!);
            Assert.AreEqual("Controller disconnected", session.StopReason);
            Assert.HasCount(1, session.Markers);
            Assert.IsFalse(session.Samples[^1].State.IsConnected);
            input.Connected = true;
            monitor.PollOnce();
            Assert.IsFalse(monitor.Snapshot.Recording);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private sealed class FakeInput : IInputSource
    {
        public bool Connected = true;
        public NormalizedInputState Read(uint userIndex) => new(Connected, userIndex, 1, 0, 0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow);
    }

    [TestMethod]
    public void CaptureRoundTripPreservesInputsMarkersAndReason()
    {
        var root = Path.Combine(Path.GetTempPath(), "capture-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path;
            using (var writer = new CaptureWriter(root, "M1 test", 2))
            {
                writer.AddSample(12, new(true, 2, 7, ControllerButtons.South, -1, 1, 0, 0, .5f, 1, DateTimeOffset.UtcNow));
                writer.AddMarker(13, "M1");
                path = writer.Complete(14, "Stopped by user");
            }
            var session = CaptureStore.Load(path);
            Assert.AreEqual("M1 test", session.Header.Name);
            Assert.HasCount(1, session.Samples);
            Assert.AreEqual(ControllerButtons.South, session.Samples[0].State.Buttons);
            Assert.AreEqual("M1", session.Markers[0].Label);
            Assert.IsTrue(session.IsComplete);
            Assert.AreEqual("Stopped by user", session.StopReason);
            var csv = Path.Combine(root, "export.csv");
            CaptureStore.ExportCsv(session, csv);
            StringAssert.Contains(File.ReadAllText(csv), "4096");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestMethod]
    public void UnfinishedSessionRetainsRecoverableReadings()
    {
        var root = Path.Combine(Path.GetTempPath(), "capture-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path;
            using (var writer = new CaptureWriter(root, "Interrupted", 0))
            {
                writer.AddSample(0, new(true, 0, 1, 0, 0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow));
                path = writer.PartialPath;
            }
            File.AppendAllText(path, "{truncated");
            var session = CaptureStore.Load(path);
            Assert.IsFalse(session.IsComplete);
            Assert.HasCount(1, session.Samples);
            Assert.IsNotEmpty(session.Warning);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestMethod]
    public void BackwardSamplesAndWrongSlotAreRejected()
    {
        var root = Path.Combine(Path.GetTempPath(), "capture-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var writer = new CaptureWriter(root, "Validation", 0);
            var sample = new NormalizedInputState(true, 0, 1, 0, 0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow);
            writer.AddSample(10, sample);
            Assert.ThrowsExactly<InvalidDataException>(() => writer.AddSample(9, sample));
            Assert.ThrowsExactly<InvalidDataException>(() => writer.AddSample(11, sample with { UserIndex = 2 }));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
