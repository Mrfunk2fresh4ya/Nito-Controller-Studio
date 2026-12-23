namespace SteelplayBridge;

/// <summary>
/// Turns live button transitions into press/release/wait steps. Fed from the input poller (not the UI timer),
/// so recorded waits carry the poller's resolution. Thread-safe: observe on the poll thread, read on the UI.
/// </summary>
public sealed class MacroRecorder
{
    private readonly object gate = new();
    private readonly List<RecordedMacroStep> steps = [];
    private ControllerButtons last;
    private TimeSpan lastChange;
    private bool active;

    public bool IsRecording { get { lock (gate) return active; } }

    /// <summary>
    /// Record left-stick directions as D-pad presses by default.
    /// DS4Windows macros store directions as D-pad codes, so recorded motions like back-back-3 are captured.
    /// </summary>
    public bool RecordLeftStickAsDPad { get; set; } = true;

    /// <summary>Same threshold DS4Windows uses for a stick direction (55/127).</summary>
    public const float StickDirectionThreshold = 55f / 127f;

    private ControllerButtons Effective(NormalizedInputState input)
    {
        var buttons = input.Buttons;
        if (!RecordLeftStickAsDPad) return buttons;
        if (input.LeftX < -StickDirectionThreshold) buttons |= ControllerButtons.DPadLeft;
        if (input.LeftX > StickDirectionThreshold) buttons |= ControllerButtons.DPadRight;
        if (input.LeftY > StickDirectionThreshold) buttons |= ControllerButtons.DPadUp;
        if (input.LeftY < -StickDirectionThreshold) buttons |= ControllerButtons.DPadDown;
        return buttons;
    }
    public bool IsFull { get { lock (gate) return steps.Count >= MacroTimeline.MaxSteps; } }
    public int Count { get { lock (gate) return steps.Count; } }

    public void Begin(ControllerButtons current, TimeSpan now)
    {
        lock (gate)
        {
            steps.Clear();
            last = current;
            lastChange = now;
            active = true;
        }
    }

    public void Observe(NormalizedInputState input, TimeSpan now)
    {
        lock (gate)
        {
            if (!active || !input.IsConnected) return;
            var current = Effective(input);
            var changed = current ^ last;
            if (changed == ControllerButtons.None) return;
            foreach (var button in Enum.GetValues<ControllerButtons>())
            {
                if (button == ControllerButtons.None || (changed & button) != button) continue;
                var pressed = (current & button) == button;
                if (steps.Count > 0) AddWait(now - lastChange);
                if (!TryAdd(new(pressed ? "ButtonDown" : "ButtonUp", ActionName(button), 0))) return;
                lastChange = now;
            }
            last = current;
        }
    }

    public RecordedMacroStep[] Snapshot() { lock (gate) return [.. steps]; }

    public RecordedMacroStep[] End()
    {
        lock (gate)
        {
            active = false;
            // Release anything still held so the macro never leaves a button stuck.
            foreach (var button in Enum.GetValues<ControllerButtons>())
                if (button != ControllerButtons.None && (last & button) == button && steps.Any(s => s.Action == ActionName(button)))
                    TryAdd(new("ButtonUp", ActionName(button), 0));
            return [.. steps];
        }
    }

    public static string ActionName(ControllerButtons button) => button switch
    {
        ControllerButtons.South => "VirtualButtonSouth",
        ControllerButtons.East => "VirtualButtonEast",
        ControllerButtons.West => "VirtualButtonWest",
        ControllerButtons.North => "VirtualButtonNorth",
        _ => button.ToString()
    };

    private void AddWait(TimeSpan elapsed)
    {
        var ms = (long)Math.Round(elapsed.TotalMilliseconds, MidpointRounding.AwayFromZero);
        // Simultaneous transitions (same poll) keep a 1 ms gap so the scheduler emits them in order.
        ms = Math.Max(1, ms);
        while (ms > 0)
        {
            var chunk = (int)Math.Min(ms, 10_000);
            if (!TryAdd(new("Wait", "", chunk))) return;
            ms -= chunk;
        }
    }

    private bool TryAdd(RecordedMacroStep step)
    {
        if (steps.Count >= MacroTimeline.MaxSteps) { active = false; return false; }
        steps.Add(step);
        return true;
    }
}
