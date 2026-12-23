using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SteelplayBridge;

/// <summary>
/// Runs a <see cref="BridgeRuntime"/> on a dedicated real-time-class thread, independent of the UI.
/// Each tick reads the pad, advances macros and submits the virtual report, so a press reaches the
/// virtual controller within about one tick (0.5 ms by default).
/// </summary>
public sealed class BridgeHost : IDisposable
{
    private readonly BridgeRuntime runtime;
    private readonly TimeSpan period;
    private readonly Thread thread;
    private volatile bool stopRequested;
    private long ticks;
    private long maxTickMicroseconds;
    private TimeSpan lastStallLog;
    /// <summary>A tick this late means Windows starved the loop (one 60 Hz frame is 16.7 ms).</summary>
    public static readonly TimeSpan StallThreshold = TimeSpan.FromMilliseconds(8);

    public BridgeHost(BridgeRuntime runtime, TimeSpan? period = null)
    {
        this.runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        this.period = period ?? DefaultPeriod;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(this.period, TimeSpan.Zero);
        thread = new Thread(Loop) { IsBackground = true, Name = "Steelplay bridge", Priority = ThreadPriority.Highest };
    }

    /// <summary>0.5 ms: well inside one USB/Bluetooth report interval and 1/33 of a 60 Hz frame.</summary>
    public static readonly TimeSpan DefaultPeriod = TimeSpan.FromMilliseconds(0.5);

    public BridgeRuntime Runtime => runtime;
    public Exception? Fault => runtime.Fault;
    public bool IsRunning => thread.IsAlive && runtime.Status == BridgeRuntimeState.Running;
    public long Ticks => Interlocked.Read(ref ticks);
    /// <summary>Worst single tick (read + macro + submit) since start, for diagnostics.</summary>
    public double MaxTickMilliseconds => Interlocked.Read(ref maxTickMicroseconds) / 1000.0;
    /// <summary>True when Windows granted the high-resolution waitable timer (Windows 10 1803+).</summary>
    public bool HighResolutionTimer { get; private set; }

    public void ResetStats() => Interlocked.Exchange(ref maxTickMicroseconds, 0);

    /// <summary>Starts the runtime (attaching the virtual pad) on the caller, then begins the loop.</summary>
    public void Start()
    {
        BridgeEventLog.Write("remapper started");
        runtime.Start();
        thread.Start();
    }

    public void Stop()
    {
        stopRequested = true;
        if (thread.IsAlive && Thread.CurrentThread != thread) thread.Join(TimeSpan.FromSeconds(2));
        runtime.Stop();
    }

    public void Dispose() => Stop();

    private void Loop()
    {
        var timerPeriodRaised = Native.TimeBeginPeriod(1) == 0;
        var timer = Native.CreateWaitableTimerExW(IntPtr.Zero, null, Native.CreateWaitableTimerHighResolution, Native.TimerAllAccess);
        HighResolutionTimer = timer != IntPtr.Zero;
        // MMCSS "Games" class keeps the loop scheduled ahead of normal desktop work.
        uint taskIndex = 0;
        var mmcss = TryAvSetMmThreadCharacteristics("Games", ref taskIndex);
        if (mmcss != IntPtr.Zero) _ = Native.AvSetMmThreadPriority(mmcss, Native.AvrtPriorityHigh);
        try
        {
            var clock = Stopwatch.StartNew();
            var next = clock.Elapsed;
            while (!stopRequested && runtime.Status == BridgeRuntimeState.Running)
            {
                var started = clock.ElapsedTicks;
                try { runtime.ProcessOnce(); }
                catch (Exception) { return; } // runtime has recorded the fault, stopped and neutralized output
                Interlocked.Increment(ref ticks);
                var micros = (clock.ElapsedTicks - started) * 1_000_000 / Stopwatch.Frequency;
                if (micros > Interlocked.Read(ref maxTickMicroseconds)) Interlocked.Exchange(ref maxTickMicroseconds, micros);
                // Record real stalls (not start-up JIT) so in-game hiccups can be matched to the log afterwards.
                var gap = clock.Elapsed - next;
                if (Ticks > 2000 && gap > StallThreshold && clock.Elapsed - lastStallLog > TimeSpan.FromSeconds(1))
                {
                    lastStallLog = clock.Elapsed;
                    BridgeEventLog.Write(FormattableString.Invariant($"loop stall: {gap.TotalMilliseconds:F1} ms late (tick took {micros / 1000.0:F2} ms)"));
                }

                next += period;
                var remaining = next - clock.Elapsed;
                if (remaining > TimeSpan.Zero) Wait(timer, remaining);
                else if (-remaining > TimeSpan.FromMilliseconds(20)) next = clock.Elapsed; // fell behind (suspend): don't burst
            }
        }
        finally
        {
            if (mmcss != IntPtr.Zero) _ = Native.AvRevertMmThreadCharacteristics(mmcss);
            if (timer != IntPtr.Zero) _ = Native.CloseHandle(timer);
            if (timerPeriodRaised) _ = Native.TimeEndPeriod(1);
        }
    }

    private static void Wait(IntPtr timer, TimeSpan duration)
    {
        if (timer != IntPtr.Zero)
        {
            var due = -Math.Max(1, duration.Ticks); // negative = relative, in 100 ns units
            if (Native.SetWaitableTimerEx(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0)
                && Native.WaitForSingleObject(timer, 100) == 0) return;
        }
        Thread.Sleep(duration.TotalMilliseconds >= 1 ? duration : TimeSpan.FromMilliseconds(1));
    }

    private static IntPtr TryAvSetMmThreadCharacteristics(string task, ref uint index)
    {
        try { return Native.AvSetMmThreadCharacteristicsW(task, ref index); }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return IntPtr.Zero; }
    }

    private static class Native
    {
        public const uint CreateWaitableTimerHighResolution = 0x00000002;
        public const uint TimerAllAccess = 0x1F0003;
        public const int AvrtPriorityHigh = 1;

        [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
        public static extern uint TimeBeginPeriod(uint milliseconds);

        [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
        public static extern uint TimeEndPeriod(uint milliseconds);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWaitableTimerEx(IntPtr timer, ref long dueTime, int period, IntPtr completion,
            IntPtr completionArg, IntPtr wakeContext, uint tolerableDelay);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("avrt.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr AvSetMmThreadCharacteristicsW(string taskName, ref uint taskIndex);

        [DllImport("avrt.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AvSetMmThreadPriority(IntPtr handle, int priority);

        [DllImport("avrt.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);
    }
}
