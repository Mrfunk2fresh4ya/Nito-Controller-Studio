using SteelplayBridge.Capture;

namespace SteelplayBridge.App;

/// <summary>The capture/record monitor, bound to a <see cref="PreferredInputSource"/> whose choice can change.</summary>
public sealed class PreferredCaptureMonitor(PreferredInputSource source) : IAsyncDisposable
{
    private readonly CaptureMonitor inner = new(source, CaptureStore.DefaultRoot);

    public InputPreference Preference { get => source.Preference; set => source.Preference = value; }
    public MonitorSnapshot Snapshot => inner.Snapshot;
    public TimeSpan Now => inner.Now;
    public event Action<NormalizedInputState, TimeSpan>? InputSampled { add => inner.InputSampled += value; remove => inner.InputSampled -= value; }
    public void StartMonitoring() => inner.StartMonitoring();
    public void SelectSlot(uint slot) => inner.SelectSlot(slot);
    public void StartRecording(string name) => inner.StartRecording(name);
    public void Mark(string label) => inner.Mark(label);
    public void StopRecording(string reason = "Stopped by user") => inner.StopRecording(reason);
    public ValueTask DisposeAsync() => inner.DisposeAsync();
}
