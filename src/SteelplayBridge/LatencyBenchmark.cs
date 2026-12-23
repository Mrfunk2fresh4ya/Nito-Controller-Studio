using System.Diagnostics;
using System.Globalization;
using SteelplayBridge.Output;

namespace SteelplayBridge;

/// <summary>
/// Measures the bridge's own added latency: time from a button press becoming readable to the virtual report
/// carrying it, through the real <see cref="BridgeHost"/> loop. Controller radio/driver and game latency are excluded.
/// </summary>
internal static class LatencyBenchmark
{
    public static int Run(int presses)
    {
        var input = new ScriptedInput();
        var output = new TimingOutput(input);
        var profile = SteelplayBridge.Profiles.ProfileCompiler.Compile(BridgeProfile.CreateDefault());
        var runtime = new BridgeRuntime(input, output, 0, profile, []);
        using var host = new BridgeHost(runtime);
        var gcBefore = GC.CollectionCount(0);
        var allocBefore = GC.GetTotalAllocatedBytes(precise: true);
        host.Start();
        Thread.Sleep(300); // let JIT and first-attach settle before measuring
        host.ResetStats();
        var random = new Random(7);
        for (var i = 0; i < presses; i++)
        {
            Thread.Sleep(random.Next(3, 9));
            // A real press arrives at any moment, not on a timer tick shared with the loop: add a random 0-1 ms spin.
            var spinUntil = Stopwatch.GetTimestamp() + (long)(random.NextDouble() * Stopwatch.Frequency / 1000);
            while (Stopwatch.GetTimestamp() < spinUntil) Thread.SpinWait(20);
            input.Press();
            Thread.Sleep(random.Next(17, 34)); // hold one to two 60 Hz frames
            input.Release();
        }
        Thread.Sleep(20);
        host.Stop();
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocBefore;
        var samples = output.Latencies.Order().ToArray();
        if (samples.Length == 0) { Console.WriteLine("No presses observed."); return 1; }
        double P(double q) => samples[Math.Min(samples.Length - 1, (int)(q * samples.Length))];
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Bridge added latency over {samples.Length} presses: median {P(0.5):F3} ms, p95 {P(0.95):F3} ms, p99 {P(0.99):F3} ms, max {samples[^1]:F3} ms"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Loop: {host.Ticks:N0} ticks, worst tick {host.MaxTickMilliseconds:F3} ms, {allocated / Math.Max(1, host.Ticks):N0} bytes allocated/tick, {GC.CollectionCount(0) - gcBefore} gen0 GCs"));
        return 0;
    }

    private sealed class ScriptedInput : IInputSource
    {
        private long pressedAt; // Stopwatch ticks; 0 = released
        private uint packet;

        public long PressedAt => Interlocked.Read(ref pressedAt);
        public void Press() { Interlocked.Increment(ref packet); Interlocked.Exchange(ref pressedAt, Stopwatch.GetTimestamp()); }
        public void Release() { Interlocked.Increment(ref packet); Interlocked.Exchange(ref pressedAt, 0); }

        public NormalizedInputState Read(uint userIndex) => new(true, userIndex, Volatile.Read(ref packet),
            PressedAt != 0 ? ControllerButtons.West : ControllerButtons.None, 0, 0, 0, 0, 0, 0, default);
    }

    private sealed class TimingOutput(ScriptedInput input) : IVirtualReportOutput
    {
        private bool down;
        public List<double> Latencies { get; } = [];

        public void UpdateReport(X360ControllerReport report)
        {
            var now = (report.Buttons & ControllerButtons.West) != 0;
            if (now && !down && input.PressedAt is var at and not 0)
                Latencies.Add(Stopwatch.GetElapsedTime(at).TotalMilliseconds);
            down = now;
        }

        public void UpdateInput(NormalizedInputState state) => throw new NotSupportedException();
        public void Activate(MacroActivation activation) { }
        public void Detach() { }
    }
}
