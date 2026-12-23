using Microsoft.VisualStudio.TestTools.UnitTesting;
using SteelplayBridge.Output;

namespace SteelplayBridge.Tests;

[TestClass]
public sealed class CorrectnessTests
{
    private static NormalizedInputState Sample(ushort buttons = 0) => new(true, 0, 1,
        (ControllerButtons)buttons, 0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow);
    private static MacroEngine Engine(params ushort[] steps) => new(
        [new MacroDefinition("M1", steps.Select(x => new ButtonChord(x)).ToArray(), "VirtualButtonA")],
        TimeSpan.FromMilliseconds(100));

    [TestMethod]
    public void RuntimeUsesInjectedMonotonicTimeoutAtBoundaryAndExpiry()
    {
        foreach (var elapsed in new[] { 100, 101 })
        {
            var clock = new Clock(); var input = new Input { State = Sample(1) }; var output = new Output();
            var runtime = new BridgeRuntime(input, output, 0,
                [new("M1", [new(1), new(2)], "VirtualButtonA")], TimeSpan.FromMilliseconds(100), clock);
            runtime.ProcessOnce();
            clock.Elapsed = elapsed;
            input.State = Sample(2) with { Timestamp = input.State.Timestamp.AddDays(-1) };
            runtime.ProcessOnce();
            Assert.AreEqual(elapsed == 100 ? 1 : 0, output.Activations);
        }
    }

    [TestMethod]
    public void DisconnectThenConnectedCannotResumeInstance()
    {
        var input = new Input { State = Sample() with { IsConnected = false } }; var output = new Output();
        var runtime = new BridgeRuntime(input, output, 0, []);
        runtime.ProcessOnce(); input.State = Sample(1); runtime.ProcessOnce();
        Assert.AreEqual(1, input.Reads); Assert.AreEqual(0, output.Updates); Assert.AreEqual(1, output.Detaches);
    }

    [TestMethod]
    public void UpdateAndMacroExceptionsCleanUpAndPreservePrimary()
    {
        foreach (bool failMacro in new[] { false, true })
        {
            var primary = new IOException("forward");
            var input = new Input { State = Sample(1) };
            var output = new Output { UpdateError = failMacro ? null : primary, MacroError = failMacro ? primary : null };
            var runtime = new BridgeRuntime(input, output, 0, [new("M1", [new(1)], "VirtualButtonA")]);
            Assert.AreSame(primary, Assert.ThrowsExactly<IOException>(runtime.ProcessOnce));
            runtime.ProcessOnce(); runtime.Stop();
            Assert.AreEqual(1, output.Detaches); Assert.AreEqual(1, input.Reads);
        }
    }

    [TestMethod]
    public void ReleaseRepressAndResetClearChordTrackingAndProgress()
    {
        var engine = Engine(0x3000);
        Assert.HasCount(1, engine.Observe(0x3000, TimeSpan.Zero));
        engine.Observe(0, TimeSpan.FromMilliseconds(1));
        Assert.HasCount(1, engine.Observe(0x3000, TimeSpan.FromMilliseconds(2)));
        engine.Reset();
        Assert.HasCount(1, engine.Observe(0x3000, TimeSpan.Zero));
        engine = Engine(1, 2);
        engine.Observe(1, TimeSpan.Zero); engine.Reset();
        Assert.HasCount(0, engine.Observe(2, TimeSpan.Zero));
    }

    [TestMethod]
    public void RepeatedMalformedReadsPreserveAllRecoveryEvidence()
    {
        var path = Path.Combine(Path.GetTempPath(), $"steelplay-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, "{ broken"); File.WriteAllText(path + ".bak", "valid backup"); File.WriteAllText(path + ".invalid", "old evidence");
            for (int i = 0; i < 2; i++) Assert.Throws<System.Text.Json.JsonException>(() => ProfileStore.Load(path));
            Assert.AreEqual("{ broken", File.ReadAllText(path));
            Assert.AreEqual("valid backup", File.ReadAllText(path + ".bak"));
            Assert.AreEqual("old evidence", File.ReadAllText(path + ".invalid"));
        }
        finally { File.Delete(path); File.Delete(path + ".bak"); File.Delete(path + ".invalid"); }
    }

    [TestMethod]
    public void ConcurrentSavesLeaveValidDestinationAndBackup()
    {
        var path = Path.Combine(Path.GetTempPath(), $"steelplay-{Guid.NewGuid():N}.json");
        try
        {
            ProfileStore.Save(path, BridgeProfile.CreateDefault());
            Parallel.For(1, 17, i => { var profile = BridgeProfile.CreateDefault(); profile.SequenceTimeoutMs = i; ProfileStore.Save(path, profile); });
            Assert.IsEmpty(ProfileValidator.Validate(ProfileStore.Load(path)));
            Assert.IsEmpty(ProfileValidator.Validate(ProfileStore.Load(path + ".bak")));
            Assert.HasCount(0, Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".*.tmp"));
        }
        finally { File.Delete(path); File.Delete(path + ".bak"); }
    }

    [TestMethod]
    public void FailedReplacePreservesOriginalBackupAndRemovesOwnTemporaryFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"steelplay-{Guid.NewGuid():N}.json");
        try
        {
            ProfileStore.Save(path, BridgeProfile.CreateDefault());
            File.WriteAllText(path + ".bak", "previous backup");
            var original = File.ReadAllBytes(path);
            using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.Throws<IOException>(() => ProfileStore.Save(path, BridgeProfile.CreateDefault()));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
            Assert.AreEqual("previous backup", File.ReadAllText(path + ".bak"));
            Assert.HasCount(0, Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".*.tmp"));
        }
        finally { File.Delete(path); File.Delete(path + ".bak"); }
    }

    [TestMethod]
    public void ProfileLoadRejectsNullsDuplicateAndUnknownPropertiesWithoutMutation()
    {
        string[] documents = ["null", "{\"Macros\":null}", "{\"SequenceTimeoutMs\":100,\"sequencetimeoutms\":200}", "{\"Unknown\":1}"];
        var path = Path.Combine(Path.GetTempPath(), $"steelplay-{Guid.NewGuid():N}.json");
        try
        {
            foreach (var document in documents)
            {
                File.WriteAllText(path, document);
                Assert.Throws<Exception>(() => ProfileStore.Load(path));
                Assert.AreEqual(document, File.ReadAllText(path));
            }
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void RuntimeTimingIgnoresWallClockJumpsAndUsesFullButtonState()
    {
        var input = new Input { State = Sample(1) }; var output = new Output();
        var runtime = new BridgeRuntime(input, output, 0,
            [new("M1", [new(1), new(3)], "VirtualButtonA")], TimeSpan.FromMilliseconds(2000));
        runtime.ProcessOnce();
        input.State = Sample(3) with { Timestamp = DateTimeOffset.UtcNow.AddDays(1) };
        runtime.ProcessOnce();
        Assert.AreEqual(1, output.Activations);
    }

    [TestMethod]
    public void StopPreventsFurtherReadsAndReports()
    {
        var input = new Input(); var output = new Output();
        var runtime = new BridgeRuntime(input, output, 0, []);
        runtime.Stop(); runtime.ProcessOnce(); runtime.Stop();
        Assert.AreEqual(0, input.Reads);
        Assert.AreEqual(0, output.Updates);
        Assert.AreEqual(1, output.Detaches);
    }

    [TestMethod]
    public void ReentrantStopDuringReadPreventsSubmission()
    {
        var input = new Input(); var output = new Output();
        var runtime = new BridgeRuntime(input, output, 0, []);
        input.OnRead = runtime.Stop;
        runtime.ProcessOnce();
        Assert.AreEqual(0, output.Updates);
    }

    [TestMethod]
    public void RuntimeRetainsPrimaryAndCleanupErrorsAndCannotResume()
    {
        var primary = new IOException("read"); var cleanup = new IOException("detach");
        var input = new Input { Error = primary }; var output = new Output { Error = cleanup };
        var runtime = new BridgeRuntime(input, output, 0, []);
        var error = Assert.ThrowsExactly<AggregateException>(runtime.ProcessOnce);
        CollectionAssert.AreEqual(new Exception[] { primary, cleanup }, error.Flatten().InnerExceptions.ToArray());
        runtime.ProcessOnce();
        Assert.AreEqual(1, input.Reads);
    }

    [TestMethod]
    public void ChordCompletesAcrossSamplesAndHeldChordDoesNotRetrigger()
    {
        var engine = Engine(0x3000);
        Assert.HasCount(0, engine.Observe(0x1000, TimeSpan.Zero));
        Assert.HasCount(1, engine.Observe(0x3000, TimeSpan.FromMilliseconds(1)));
        Assert.HasCount(0, engine.Observe(0x3000, TimeSpan.FromMilliseconds(2)));
    }

    [TestMethod]
    public void SequenceRetainsLongestPrefixAfterMismatchAndCompletion()
    {
        var engine = Engine(1, 2, 1, 4);
        int matches = 0;
        ushort[] samples = [1, 2, 1, 2, 1, 4];
        for (int i = 0; i < samples.Length; i++) matches += engine.Observe(samples[i], TimeSpan.FromMilliseconds(i)).Count;
        Assert.AreEqual(1, matches);
        engine = Engine(1, 2, 1);
        matches = 0;
        samples = [1, 2, 1, 2, 1];
        for (int i = 0; i < samples.Length; i++) matches += engine.Observe(samples[i], TimeSpan.FromMilliseconds(i)).Count;
        Assert.AreEqual(2, matches);
    }

    [TestMethod]
    public void DefinitionsAreCopiedAndInvalidDefinitionsRejected()
    {
        var steps = new[] { new ButtonChord(1) };
        var engine = new MacroEngine([new("M1", steps, "VirtualButtonA")], TimeSpan.FromMilliseconds(100));
        steps[0] = new ButtonChord(2);
        Assert.HasCount(1, engine.Observe(1, TimeSpan.Zero));
        Assert.ThrowsExactly<ArgumentException>(() => Engine(0));
        Assert.ThrowsExactly<ArgumentException>(() => Engine(0x0400));
        Assert.ThrowsExactly<ArgumentException>(() => new MacroEngine(
            [new("M1", [new(1)], "VirtualButtonA"), new("m1", [new(2)], "VirtualButtonB")], TimeSpan.FromMilliseconds(100)));
    }

    [TestMethod]
    public void BackwardTimeIsRejectedEvenOnRelease()
    {
        var engine = Engine(1, 2);
        engine.Observe(1, TimeSpan.FromMilliseconds(10));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => engine.Observe(0, TimeSpan.FromMilliseconds(9)));
    }

    [TestMethod]
    public void LegacyLoadAndSaveCannotBypassValidation()
    {
        var path = Path.Combine(Path.GetTempPath(), $"steelplay-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, "{\"SequenceTimeoutMs\":0}");
            Assert.ThrowsExactly<InvalidDataException>(() => BridgeProfile.LoadOrCreate(path));
            var profile = BridgeProfile.CreateDefault(); profile.SequenceTimeoutMs = 0;
            Assert.ThrowsExactly<InvalidDataException>(() => profile.Save(path));
            Assert.AreEqual("{\"SequenceTimeoutMs\":0}", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void NullProfileMembersReturnValidationErrors()
    {
        var profile = BridgeProfile.CreateDefault(); profile.Macros = null!;
        Assert.IsNotEmpty(ProfileValidator.Validate(profile));
        profile = BridgeProfile.CreateDefault(); profile.Macros["M1"] = null!;
        Assert.IsNotEmpty(ProfileValidator.Validate(profile));
    }

    [TestMethod]
    public void SaveDoesNotTouchAnotherOperationsTemporaryFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"steelplay-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path + ".tmp", "other writer");
            ProfileStore.Save(path, BridgeProfile.CreateDefault());
            Assert.AreEqual("other writer", File.ReadAllText(path + ".tmp"));
        }
        finally { File.Delete(path); File.Delete(path + ".tmp"); }
    }

    [TestMethod]
    public void VigemPreservesSubmitAndBothCleanupFailures()
    {
        var backend = new Backend(); var controller = new VigemController(backend); controller.Attach();
        var error = Assert.ThrowsExactly<AggregateException>(() => controller.UpdateInput(Sample(1)));
        string[] expected = ["submit", "neutral", "detach"];
        CollectionAssert.AreEqual(expected, error.Flatten().InnerExceptions.Select(x => x.Message).ToArray());
        Assert.AreEqual(VirtualControllerState.Faulted, controller.State);
    }

    [TestMethod]
    public void VigemDetachReportsNeutralFailureEvenIfDetachSucceeds()
    {
        var backend = new Backend { FailDetach = false }; var controller = new VigemController(backend); controller.Attach();
        Assert.ThrowsExactly<IOException>(controller.Detach);
        Assert.AreEqual(VirtualControllerState.Faulted, controller.State);
    }

    private sealed class Input : IInputSource
    {
        public NormalizedInputState State = Sample();
        public int Reads; public Exception? Error; public Action? OnRead;
        public NormalizedInputState Read(uint index) { Reads++; OnRead?.Invoke(); if (Error is not null) throw Error; return State; }
    }
    private sealed class Output : IVirtualControllerOutput
    {
        public int Updates; public int Detaches; public int Activations; public Exception? Error;
        public Exception? UpdateError; public Exception? MacroError;
        public void UpdateInput(NormalizedInputState state) { Updates++; if (UpdateError is not null) throw UpdateError; }
        public void Activate(MacroActivation activation) { Activations++; if (MacroError is not null) throw MacroError; }
        public void Detach() { Detaches++; if (Error is not null) throw Error; }
    }
    private sealed class Clock : TimeProvider
    {
        public long Elapsed;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Elapsed;
    }
    private sealed class Backend : IVigemBackend
    {
        public bool FailDetach = true; private int submits;
        public VirtualControllerPreflight Preflight() => new(true, "test", new(true, false));
        public void Attach() { }
        public void Submit(X360ControllerReport report) => throw new IOException(++submits == 1 ? "submit" : "neutral");
        public void Detach() { if (FailDetach) throw new IOException("detach"); }
        public void Dispose()
        {
        }
    }
}
