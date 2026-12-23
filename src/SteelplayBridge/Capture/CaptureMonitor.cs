namespace SteelplayBridge.Capture;

public sealed record MonitorSnapshot(NormalizedInputState Input, bool Recording, int Samples, int Markers,
    double ElapsedMs, string Status, string Error, string? SavedPath, int SaveRevision);

public sealed class CaptureMonitor : IAsyncDisposable
{
    private readonly IInputSource source;
    private readonly string root;
    private readonly TimeProvider clock;
    private readonly object gate = new();
    private readonly CancellationTokenSource cancel = new();
    private Task? loop;
    private CaptureWriter? capture;
    private long started;
    private long lastRead;
    private uint slot;
    private bool disposed;
    private MonitorSnapshot snapshot = new(default, false, 0, 0, 0, "Select a controller slot", "", null, 0);
    private readonly long origin;
    public MonitorSnapshot Snapshot => Volatile.Read(ref snapshot);

    /// <summary>Monotonic time on the same base passed to <see cref="InputSampled"/>.</summary>
    public TimeSpan Now => clock.GetElapsedTime(origin);

    /// <summary>Raised on the poll thread for every sample, with <see cref="Now"/>-based time. Handlers must be fast.</summary>
    public event Action<NormalizedInputState, TimeSpan>? InputSampled;

    public CaptureMonitor(IInputSource source, string root, TimeProvider? clock = null)
    {
        this.source = source ?? throw new ArgumentNullException(nameof(source));
        this.root = root;
        this.clock = clock ?? TimeProvider.System;
        origin = this.clock.GetTimestamp();
    }

    public void StartMonitoring()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            loop ??= Task.Run(PollAsync);
        }
    }

    public void SelectSlot(uint selectedSlot)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(selectedSlot, 3u);
        lock (gate)
        {
            if (capture is not null) throw new InvalidOperationException("Stop recording before changing controller slots.");
            slot = selectedSlot;
            snapshot = snapshot with { Input = default, Status = "Waiting for selected slot", Error = "" };
        }
    }

    public void StartRecording(string name)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (capture is not null) throw new InvalidOperationException("A recording is already active.");
            if (!snapshot.Input.IsConnected || clock.GetElapsedTime(lastRead).TotalMilliseconds > 500)
                throw new InvalidOperationException("No fresh input. Turn on the controller and select its connected slot.");
            capture = new CaptureWriter(root, name, slot);
            started = clock.GetTimestamp();
            try { capture.AddSample(0, snapshot.Input); }
            catch { capture.Dispose(); capture = null; throw; }
            snapshot = snapshot with { Recording = true, Samples = 1, Markers = 0, ElapsedMs = 0, Status = "Recording", Error = "" };
        }
    }

    public void Mark(string label)
    {
        lock (gate)
        {
            if (capture is null) throw new InvalidOperationException("Start recording before adding a marker.");
            capture.AddMarker(Elapsed(), label);
            snapshot = snapshot with { Markers = capture.MarkerCount };
        }
    }

    public void StopRecording(string reason = "Stopped by user")
    {
        lock (gate) { if (capture is not null) Finish(reason); }
    }

    // Single sample operation is also the deterministic test boundary.
    public void PollOnce()
    {
        lock (gate)
        {
            if (disposed) return;
            try
            {
                var input = source.Read(slot);
                lastRead = clock.GetTimestamp();
                snapshot = snapshot with { Input = input };
                InputSampled?.Invoke(input, clock.GetElapsedTime(origin, lastRead));
                if (capture is not null)
                {
                    var elapsed = Elapsed();
                    capture.AddSample(elapsed, input);
                    snapshot = snapshot with { Samples = capture.SampleCount, ElapsedMs = elapsed };
                    if (!input.IsConnected) Finish("Controller disconnected");
                    else if (capture.SampleCount >= CaptureWriter.MaxSamples || elapsed >= CaptureWriter.MaxDurationMs) Finish("Capture limit reached");
                }
                else snapshot = snapshot with { Status = input.IsConnected ? "Live input · ready to record" : "No controller connected in this slot" };
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                var partial = capture?.PartialPath;
                try { capture?.Dispose(); }
                catch (IOException) { /* The partial path remains visible for recovery. */ }
                capture = null;
                snapshot = snapshot with { Recording = false, Status = "Capture error", Error = error.Message,
                    SavedPath = partial ?? snapshot.SavedPath, SaveRevision = snapshot.SaveRevision + 1 };
            }
        }
    }

    private double Elapsed() => clock.GetElapsedTime(started).TotalMilliseconds;

    private void Finish(string reason)
    {
        var current = capture!;
        capture = null;
        try
        {
            var path = current.Complete(Elapsed(), reason);
            snapshot = snapshot with { Recording = false, Status = reason + " · saved", SavedPath = path,
                SaveRevision = snapshot.SaveRevision + 1 };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            snapshot = snapshot with { Recording = false, Status = "Save incomplete", Error = error.Message,
                SavedPath = current.PartialPath, SaveRevision = snapshot.SaveRevision + 1 };
            throw;
        }
        finally { current.Dispose(); }
    }

    private async Task PollAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(8));
        try { do { PollOnce(); } while (await timer.WaitForNextTickAsync(cancel.Token).ConfigureAwait(false)); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        Task? running;
        Exception? saveError = null;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            try { if (capture is not null) Finish("Application closed"); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { saveError = error; }
            finally { cancel.Cancel(); }
            running = loop;
        }
        // Always stop the poller and release the token, even when the final save failed.
        try { if (running is not null) await running.ConfigureAwait(false); }
        finally { cancel.Dispose(); }
        if (saveError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(saveError).Throw();
    }
}
